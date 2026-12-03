using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record ReferralEvidenceInput(Guid EvidenceKey,string Kind,Guid Counterparty,string SubjectReference,string ContractReference,
    DateTimeOffset ExecutedAt,DocumentFileInput File);
internal sealed record ReferralEvidenceView(Guid EvidenceKey,string Kind,Guid Counterparty,string SubjectReference,string ContractReference,
    DateTime ExecutedAt,string Digest,DateTime? BuyerConfirmedAt,DateTime? CounterpartyConfirmedAt);
internal sealed record ReferralEvidenceConfirmation(string Digest);
internal sealed record ReferralEvidenceVerification(string Digest,string ReviewNote);
internal sealed record ReferralResultClaimView(Guid EvidenceKey,decimal EligibleFee);

public sealed partial class HostedShopCommerce
{
    private const string ReferralEvidenceColumns="""
        EvidenceKey,Kind,Counterparty,SubjectReference,ContractReference,ExecutedAt,Digest,BuyerConfirmedAt,CounterpartyConfirmedAt
        """;

    internal async Task<ReferralEvidenceView> SubmitReferralEvidenceAsync(Guid key,Guid actor,ReferralEvidenceInput input,
        DateTimeOffset now,IDataProtectionProvider protection,CancellationToken ct)
    {
        var subject=NormalizeReferralReference(input.SubjectReference);
        var contract=NormalizeReferralReference(input.ContractReference);
        if(input.EvidenceKey==Guid.Empty || input.Kind is not ("Intent" or "ExecutedLease" or "ExecutedSupply") || input.ExecutedAt>now)
            throw new ShopRegistrationException("请提供签约对象、正式凭据或意向记录及实际签约时间。",400);
        var bytes=WrittenDocument(input.File);
        var digest=Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var (basis,quote)=await LockReferralBaseAsync(db,tx,key,ct);
        if(actor!=quote.Worker) throw ReferralMissing();
        await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        if(!quote.HasAuthorization || input.Counterparty!=quote.Counterparty || subject!=quote.SubjectReference
            || input.ExecutedAt.UtcDateTime<quote.ApprovedAt || input.ExecutedAt.UtcDateTime>quote.ResultUntil)
            throw ReferralConflict("凭据中的对象、标的或签约时间与原引荐约定不符。");
        var protector=await DocumentProtectionAsync(db,tx,protection,quote.QuoteKey,input.EvidenceKey,ct);
        var view=await db.QuerySingleOrDefaultAsync<ReferralEvidenceView>(new CommandDefinition($"""
            INSERT INTO dbo.ReferralEvidence(EvidenceKey,BaseOrderId,Kind,Counterparty,SubjectReference,ContractReference,
                ExecutedAt,Digest,Payload,SubmittedBy)
            VALUES(@EvidenceKey,@Id,@Kind,@Counterparty,@subject,@contract,@executedAt,@digest,@payload,@actor)
            ON CONFLICT DO NOTHING RETURNING {ReferralEvidenceColumns}
            """,new{basis.Id,input.EvidenceKey,input.Kind,input.Counterparty,subject,contract,executedAt=input.ExecutedAt.UtcDateTime,digest,
                payload=protector.Protect(bytes),actor},tx,cancellationToken:ct))
            ?? throw ReferralConflict("该凭据编号或同类文件已经提交。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"SubmitReferralEvidence",actor,null,
            new{view.EvidenceKey,view.Kind,view.SubjectReference,view.ContractReference,view.ExecutedAt,view.Digest},ct);
        await tx.CommitAsync(ct);
        return view;
    }

    internal async Task<DocumentAsset> ReadReferralEvidenceAsync(Guid key,Guid evidenceKey,Guid actor,bool review,
        IDataProtectionProvider protection,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var (basis,quote)=await LockReferralBaseAsync(db,tx,key,ct);
        var evidence=await ReadReferralEvidenceCoreAsync(db,tx,basis.Id,evidenceKey,ct);
        if(review)
        {
            await RequireReferralReviewerAsync(db,tx,key,quote,actor,ct);
            if(evidence.BuyerConfirmedAt is null || evidence.CounterpartyConfirmedAt is null) throw ReferralMissing();
        }
        else if(actor!=quote.Worker && actor!=quote.Buyer && actor!=quote.Counterparty)
            throw ReferralMissing();
        if(actor==quote.Worker)
            await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var bytes=await db.ExecuteScalarAsync<byte[]>(new CommandDefinition("""
            SELECT Payload FROM dbo.ReferralEvidence WHERE BaseOrderId=@Id AND EvidenceKey=@evidenceKey
            """,new{basis.Id,evidenceKey},tx,cancellationToken:ct));
        var result=await OpenDocumentAssetAsync(db,tx,protection,quote.QuoteKey,evidenceKey,evidence.Digest,bytes!,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ReferralEvidenceAccess(EvidenceKey,Actor) VALUES(@evidenceKey,@actor) ON CONFLICT DO NOTHING
            """,new{evidenceKey,actor},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,review?"ReadReferralEvidenceForReview":"ReadReferralEvidence",actor,null,
            new{evidenceKey,evidence.Digest},ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<ReferralEvidenceView> ConfirmReferralEvidenceAsync(Guid key,Guid evidenceKey,Guid actor,
        ReferralEvidenceConfirmation input,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var (basis,quote)=await LockReferralBaseAsync(db,tx,key,ct);
        if(actor!=quote.Buyer && actor!=quote.Counterparty) throw ReferralMissing();
        var evidence=await ReadReferralEvidenceCoreAsync(db,tx,basis.Id,evidenceKey,ct);
        if(!quote.HasAuthorization || evidence.Digest!=input.Digest || !await ReferralEvidenceWasReadAsync(db,tx,evidenceKey,actor,ct))
            throw ReferralConflict("须先查阅并确认本人交易的同一份签约凭据。");
        var buyer=actor==quote.Buyer;
        if(buyer?evidence.BuyerConfirmedAt is null:evidence.CounterpartyConfirmedAt is null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ReferralEvidence SET
                    BuyerConfirmedAt=CASE WHEN @buyer THEN clock_timestamp() ELSE BuyerConfirmedAt END,
                    CounterpartyConfirmedAt=CASE WHEN NOT @buyer THEN clock_timestamp() ELSE CounterpartyConfirmedAt END
                WHERE BaseOrderId=@Id AND EvidenceKey=@evidenceKey
                """,new{basis.Id,evidenceKey,buyer},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ConfirmReferralEvidence",actor,null,new{evidenceKey,evidence.Digest},ct);
        }
        var result=await ReadReferralEvidenceCoreAsync(db,tx,basis.Id,evidenceKey,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<ReferralResultClaimView> VerifyReferralEvidenceAsync(Guid key,Guid evidenceKey,Guid reviewer,
        ReferralEvidenceVerification input,CancellationToken ct)
    {
        var note=DisputeText(input.ReviewNote);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var (basis,quote)=await LockReferralBaseAsync(db,tx,key,ct);
        await RequireReferralReviewerAsync(db,tx,key,quote,reviewer,ct);
        var evidence=await ReadReferralEvidenceCoreAsync(db,tx,basis.Id,evidenceKey,ct);
        if(!quote.HasAuthorization || basis.State!="Recognized" || await ReferralDisputedAsync(db,tx,quote.QuoteKey,ct)
            || evidence.BuyerConfirmedAt is null || evidence.CounterpartyConfirmedAt is null || evidence.Kind!=quote.RequiredEvent
            || evidence.Counterparty!=quote.Counterparty || evidence.SubjectReference!=quote.SubjectReference
            || evidence.ExecutedAt<quote.ApprovedAt || evidence.ExecutedAt>quote.ResultUntil || evidence.Digest!=input.Digest
            || !await ReferralEvidenceWasReadAsync(db,tx,evidenceKey,reviewer,ct)
            || !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.ReferralBaseProof WHERE OrderId=@Id AND AcceptedAt IS NOT NULL AND RecordedAt<=@ExecutedAt)
                """,new{basis.Id,evidence.ExecutedAt},tx,cancellationToken:ct)))
            throw ReferralConflict("须核验已授权的正式签约、双方确认、原引荐记录及收费条件。意向书或未决争议均不能触发收费。");
        var parties=new[]{quote.Buyer,quote.Counterparty}.Order().ToArray();
        var prior=await ReadApprovedReferralEvidenceAsync(db,tx,basis.Id,ct);
        if(prior is {} previous && previous!=evidenceKey)
            throw ReferralConflict("本单已有其他核验成交凭据。");
        if(prior is null)
        {
            var inserted=await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ReferralResultClaim(BaseOrderId,EvidenceKey,LowParty,HighParty,ContractReference,Digest,ApprovedBy)
                VALUES(@Id,@evidenceKey,@low,@high,@ContractReference,@Digest,@reviewer) ON CONFLICT DO NOTHING
                """,new{basis.Id,evidenceKey,low=parties[0],high=parties[1],evidence.ContractReference,evidence.Digest,reviewer},
                tx,cancellationToken:ct));
            if(inserted!=1) throw ReferralConflict("同一签约或书面凭据已经登记，不能重复收费。");
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"VerifyReferralCondition",reviewer,null,
                new{evidenceKey,evidence.Digest,note,quote.ResultFee},ct);
        }
        await tx.CommitAsync(ct);
        return new(evidenceKey,quote.ResultFee);
    }

    internal async Task<StoreOrder> CheckoutReferralResultAsync(Guid key,Guid buyer,string subject,ReferralResultCheckout input,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{operation="ReferralResultCheckout",key,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var (basis,quote)=await LockReferralBaseAsync(db,tx,key,ct);
            if(quote.Buyer!=buyer) throw ReferralMissing();
            if(!quote.HasAuthorization || quote.ApprovedAt is null || basis.State!="Recognized"
                || await ReferralDisputedAsync(db,tx,quote.QuoteKey,ct)
                || await ReadApprovedReferralEvidenceAsync(db,tx,basis.Id,ct)!=input.EvidenceKey
                || quote.ResultFee!=input.ExpectedAmount || await ReferralOrderExistsAsync(db,tx,quote.QuoteKey,"Result",ct))
                throw ReferralConflict("成交费用尚未具备付款条件、存在争议或已有实际付款单。");
            var id=await InsertStocklessServiceOrderAsync(db,tx,input.RequestId,subject,buyer,input.EvidenceKey,
                quote.Category=="S11"?"核验成交佣金":"核验结果服务费",quote.ResultFee,1,hash,ct,"ReferralResultCheckout");
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ReferralPayment(OrderId,QuoteKey,Kind) VALUES(@id,@QuoteKey,'Result')
                """,new{id,quote.QuoteKey},tx,cancellationToken:ct));
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    private static async Task<(ReferralPayment Basis,ReferralQuoteView Quote)> LockReferralBaseAsync(NpgsqlConnection db,
        NpgsqlTransaction tx,Guid key,CancellationToken ct)
    {
        await RequireCrewWritesAsync(db,tx,ct);
        var initial=await ReadReferralPaymentAsync(db,tx,key,ct);
        if(initial.Kind!="Base") throw ReferralMissing();
        var quote=await ReadReferralQuoteAsync(db,tx,initial.QuoteKey,ct,true);
        await DisputeOrderAsync(db,tx,key,null,ct);
        var payment=await ReadReferralPaymentAsync(db,tx,key,ct);
        if(!payment.Paid || payment.State is "Refunded" or "RefundPending")
            throw ReferralConflict("引荐基础费尚未付清或正在退款。");
        return (payment,quote);
    }

    private static async Task RequireReferralReviewerAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,ReferralQuoteView quote,
        Guid reviewer,CancellationToken ct)
    {
        if(reviewer==quote.Counterparty || reviewer==quote.Worker)
            throw new ShopRegistrationException("引荐参与人不能复核成交凭据。",403);
        await RequireIndependentReviewerAsync(db,tx,await DisputeOrderAsync(db,tx,key,null,ct),reviewer,ct);
    }

    private static Task<bool> ReferralEvidenceWasReadAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid evidenceKey,Guid actor,CancellationToken ct)=>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ReferralEvidenceAccess WHERE EvidenceKey=@evidenceKey AND Actor=@actor)
            """,new{evidenceKey,actor},tx,cancellationToken:ct));

    private static async Task<ReferralEvidenceView> ReadReferralEvidenceCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,
        Guid evidenceKey,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<ReferralEvidenceView>(new CommandDefinition($"""
            SELECT {ReferralEvidenceColumns} FROM dbo.ReferralEvidence WHERE BaseOrderId=@id AND EvidenceKey=@evidenceKey
            """,new{id,evidenceKey},tx,cancellationToken:ct))??throw ReferralMissing();

    private static async Task<ReferralEvidenceView[]> ReadReferralEvidenceListAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        (await db.QueryAsync<ReferralEvidenceView>(new CommandDefinition($"""
            SELECT {ReferralEvidenceColumns} FROM dbo.ReferralEvidence WHERE BaseOrderId=@id ORDER BY SubmittedAt,EvidenceKey
            """,new{id},tx,cancellationToken:ct))).ToArray();

    private static Task<Guid?> ReadApprovedReferralEvidenceAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT EvidenceKey FROM dbo.ReferralResultClaim WHERE BaseOrderId=@id
            """,new{id},tx,cancellationToken:ct));
}
