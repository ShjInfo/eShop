using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record ReferralQuoteInput(Guid QuoteKey,string Category,Guid Buyer,Guid Counterparty,Guid Worker,string SubjectReference,
    string Scope,decimal BaseFee,decimal ResultFee,DateTimeOffset BaseDueAt,DateTimeOffset ResultUntil);
internal sealed record ReferralQuoteView(Guid QuoteKey,string Category,Guid Buyer,Guid Counterparty,Guid Worker,string SubjectReference,
    string Scope,decimal BaseFee,decimal ResultFee,DateTime BaseDueAt,DateTime ResultUntil,DateTime? AuthorizedAt,DateTime? RevokedAt,
    DateTime? ApprovedAt)
{
    public string RequiredEvent=>Category=="S11"?"ExecutedLease":"ExecutedSupply";
    public bool HasAuthorization=>AuthorizedAt.HasValue && !RevokedAt.HasValue;
}
internal sealed record ReferralAuthorization(Guid QuoteKey,string Category,Guid Buyer,Guid Worker,string SubjectReference,string Scope,
    DateTime ResultUntil,DateTime? AuthorizedAt,DateTime? RevokedAt);
internal sealed record ReferralApproval(decimal ExpectedBaseFee,decimal ExpectedResultFee);
internal sealed record ReferralCheckout(Guid RequestId,decimal ExpectedAmount);
internal sealed record ReferralResultCheckout(Guid RequestId,Guid EvidenceKey,decimal ExpectedAmount);
internal sealed record ReferralProofInput(string Statement);
internal sealed record ReferralProof(Guid ProofKey,string Statement,DateTime? AcceptedAt);
internal sealed record ReferralPaymentView(Guid OrderKey,string Kind,string State,decimal QuotedAmount,decimal PaidAmount,
    decimal RecognizedAmount,decimal RefundedAmount);
internal sealed record ReferralView(ReferralQuoteView Quote,ReferralPaymentView[] Payments,ReferralProof? BaseProof,
    ReferralEvidenceView[] Evidence,Guid? VerifiedEvidenceKey,bool FeeFrozen);

public sealed partial class HostedShopCommerce
{
    private const string ReferralQuoteColumns="""
        QuoteKey,Category,Buyer,Counterparty,Worker,SubjectReference,Scope,BaseFee,ResultFee,BaseDueAt,ResultUntil,AuthorizedAt,
        RevokedAt,ApprovedAt
        """;

    internal async Task<ReferralQuoteView> PublishReferralAsync(Guid actor,ReferralQuoteInput input,DateTimeOffset now,CancellationToken ct)
    {
        var subject=NormalizeReferralReference(input.SubjectReference);
        var scope=CleaningText(input.Scope,600);
        if(input.QuoteKey==Guid.Empty || input.Category is not ("S11" or "S12") || input.Buyer==Guid.Empty || input.Worker==Guid.Empty
            || input.Counterparty==Guid.Empty || input.Buyer==input.Counterparty || input.Worker==input.Buyer || input.Worker==input.Counterparty
            || input.Buyer==actor || input.Counterparty==actor || input.BaseDueAt<=now || input.ResultUntil<input.BaseDueAt
            || input.ResultUntil>now.AddDays(30) || !ReferralPrice(input.BaseFee) || !ReferralPrice(input.ResultFee))
            throw new ShopRegistrationException("请核对引荐双方、经办人员、标的、基础费、成交条件和有效期。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        await RequireCrewWorkerAsync(db,tx,input.Worker,await CrewOwnerAsync(db,tx,ct),ct);
        var quote=await db.QuerySingleOrDefaultAsync<ReferralQuoteView>(new CommandDefinition($"""
            INSERT INTO dbo.ReferralQuote(QuoteKey,Category,Buyer,Counterparty,Worker,SubjectReference,Scope,BaseFee,ResultFee,
                BaseDueAt,ResultUntil,PublishedBy)
            VALUES(@QuoteKey,@Category,@Buyer,@Counterparty,@Worker,@subject,@scope,@BaseFee,@ResultFee,@baseDue,@until,@actor)
            ON CONFLICT DO NOTHING RETURNING {ReferralQuoteColumns}
            """,new{input.QuoteKey,input.Category,input.Buyer,input.Counterparty,input.Worker,subject,scope,input.BaseFee,input.ResultFee,
                baseDue=input.BaseDueAt.UtcDateTime,until=input.ResultUntil.UtcDateTime,actor},tx,cancellationToken:ct))
            ?? throw ReferralConflict("报价编号已使用。");
        await ShopAuditWriter.WriteAsync(db,tx,"ReferralQuote",quote.QuoteKey,"Publish",actor,null,quote,ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<ReferralAuthorization> ReadReferralAuthorizationAsync(Guid key,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var quote=await ReadReferralQuoteAsync(db,tx,key,ct);
        if(quote.Counterparty!=actor) throw ReferralMissing();
        await tx.CommitAsync(ct);
        return ReferralGrant(quote);
    }

    internal async Task<ReferralAuthorization> SetReferralAuthorizationAsync(Guid key,Guid actor,bool authorize,DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var quote=await ReadReferralQuoteAsync(db,tx,key,ct,true);
        if(quote.Counterparty!=actor) throw ReferralMissing();
        if(authorize)
        {
            if(quote.RevokedAt.HasValue || quote.BaseDueAt<=now.UtcDateTime)
                throw ReferralConflict("引荐授权已撤回或报价已过期，请另行确认新的引荐约定。");
            if(quote.AuthorizedAt is null)
            {
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.ReferralQuote SET AuthorizedAt=clock_timestamp() WHERE QuoteKey=@key
                    """,new{key},tx,cancellationToken:ct));
                await ShopAuditWriter.WriteAsync(db,tx,"ReferralQuote",key,"AuthorizeIntroduction",actor,null,
                    new{quote.Buyer,quote.Worker,quote.SubjectReference},ct);
            }
        }
        else if(quote.RevokedAt is null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ReferralQuote SET RevokedAt=clock_timestamp() WHERE QuoteKey=@key
                """,new{key},tx,cancellationToken:ct));
            // An unpaid payment request cannot survive the withdrawal of authority.
            await VoidPendingReferralPaymentsAsync(db,tx,key,ct);
            await ShopAuditWriter.WriteAsync(db,tx,"ReferralQuote",key,"RevokeIntroduction",actor,null,new{quote.SubjectReference},ct);
        }
        var updated=await ReadReferralQuoteAsync(db,tx,key,ct);
        await tx.CommitAsync(ct);
        return ReferralGrant(updated);
    }

    internal async Task<ReferralView> ReadReferralAsync(Guid key,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var quote=await ReadReferralQuoteAsync(db,tx,key,ct);
        if(actor!=quote.Buyer && actor!=quote.Worker) throw ReferralMissing();
        if(actor==quote.Worker) await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var payments=(await db.QueryAsync<ReferralPaymentView>(new CommandDefinition("""
            SELECT o.ShopOrderKey AS OrderKey,r.Kind,r.State,o.PayableAmount AS QuotedAmount,o.ConfirmedPaidAmount AS PaidAmount,
                coalesce((SELECT sum(a.Amount) FROM dbo.AccountsReceivable a WHERE a.ShopOrderId=o.Id),0) AS RecognizedAmount,
                o.RefundedAmount FROM dbo.ReferralPayment r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
            WHERE r.QuoteKey=@key ORDER BY r.Kind
            """,new{key},tx,cancellationToken:ct))).ToArray();
        var basis=await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT OrderId FROM dbo.ReferralPayment WHERE QuoteKey=@key AND Kind='Base'
            """,new{key},tx,cancellationToken:ct));
        var proof=basis.HasValue ? await ReadReferralProofAsync(db,tx,basis.Value,ct) : null;
        var evidence=basis.HasValue ? await ReadReferralEvidenceListAsync(db,tx,basis.Value,ct) : [];
        var verified=await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT EvidenceKey FROM dbo.ReferralResultClaim WHERE BaseOrderId=@basis
            """,new{basis},tx,cancellationToken:ct));
        var unresolved=await ReferralDisputedAsync(db,tx,key,ct);
        await tx.CommitAsync(ct);
        return new(quote,payments,proof,evidence,verified,unresolved);
    }

    internal async Task<ReferralQuoteView> ApproveReferralAsync(Guid key,Guid buyer,ReferralApproval input,DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var quote=await ReadReferralQuoteAsync(db,tx,key,ct,true);
        if(quote.Buyer!=buyer) throw ReferralMissing();
        if(!quote.HasAuthorization || quote.BaseDueAt<=now.UtcDateTime || input.ExpectedBaseFee!=quote.BaseFee || input.ExpectedResultFee!=quote.ResultFee)
            throw ReferralConflict("请核对有效的引荐授权、基础费及条件成交费。");
        if(quote.ApprovedAt is null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ReferralQuote SET ApprovedAt=clock_timestamp() WHERE QuoteKey=@key
                """,new{key},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ReferralQuote",key,"ApproveFees",buyer,null,
                new{quote.BaseFee,quote.ResultFee,quote.RequiredEvent,quote.Counterparty,quote.SubjectReference},ct);
        }
        var result=await ReadReferralQuoteAsync(db,tx,key,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<StoreOrder> CheckoutReferralBaseAsync(Guid key,Guid buyer,string subject,ReferralCheckout input,DateTimeOffset now,
        CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{operation="ReferralBaseCheckout",key,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var quote=await ReadReferralQuoteAsync(db,tx,key,ct,true);
            if(quote.Buyer!=buyer) throw ReferralMissing();
            if(!quote.HasAuthorization || quote.ApprovedAt is null || quote.BaseDueAt<=now.UtcDateTime || quote.BaseFee!=input.ExpectedAmount
                || await ReferralOrderExistsAsync(db,tx,key,"Base",ct))
                throw ReferralConflict("只有经客户确认、授权有效的原基础费才可下单。");
            await RequireCrewWorkerAsync(db,tx,quote.Worker,await CrewOwnerAsync(db,tx,ct),ct);
            var id=await InsertStocklessServiceOrderAsync(db,tx,input.RequestId,subject,buyer,key,"引荐基础服务费",quote.BaseFee,1,hash,ct,
                "ReferralBaseCheckout");
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET StockPaymentDeadline=least(StockPaymentDeadline,@BaseDueAt) WHERE Id=@id;
                INSERT INTO dbo.ReferralPayment(OrderId,QuoteKey,Kind) VALUES(@id,@key,'Base')
                """,new{id,key,quote.BaseDueAt},tx,cancellationToken:ct));
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    internal async Task<ReferralProof> RecordReferralProofAsync(Guid key,Guid actor,ReferralProofInput input,DateTimeOffset now,CancellationToken ct)
    {
        var statement=CleaningText(input.Statement,1200);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var preliminary=await ReadReferralPaymentAsync(db,tx,key,ct);
        var quote=await ReadReferralQuoteAsync(db,tx,preliminary.QuoteKey,ct,true);
        await DisputeOrderAsync(db,tx,key,null,ct);
        var order=await ReadReferralPaymentAsync(db,tx,key,ct);
        if(actor!=quote.Worker || order.Kind!="Base") throw ReferralMissing();
        await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        if(!order.Paid || order.State!="Open" || !quote.HasAuthorization || now.UtcDateTime>quote.BaseDueAt)
            throw ReferralConflict("请核对实收、引荐授权与约定的履约期限。");
        var proof=await db.QuerySingleOrDefaultAsync<ReferralProof>(new CommandDefinition("""
            INSERT INTO dbo.ReferralBaseProof(OrderId,ProofKey,Statement,RecordedBy) VALUES(@Id,@proofKey,@statement,@actor)
            ON CONFLICT DO NOTHING RETURNING ProofKey,Statement,AcceptedAt
            """,new{order.Id,proofKey=Guid.NewGuid(),statement,actor},tx,cancellationToken:ct))
            ?? throw ReferralConflict("已有引荐凭据，请查看或通过争议复核。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"RecordIntroduction",actor,null,new{proof.ProofKey},ct);
        await tx.CommitAsync(ct);
        return proof;
    }

    internal async Task<Guid> AcceptReferralProofAsync(Guid key,Guid proofKey,Guid buyer,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        await DisputeOrderAsync(db,tx,key,buyer,ct);
        var order=await ReadReferralPaymentAsync(db,tx,key,ct);
        if(order.Kind!="Base" || !order.Paid || order.State!="Open" || await ReferralDisputedAsync(db,tx,order.QuoteKey,ct))
            throw ReferralConflict("订单尚未付清、已结算或存在待处理争议。");
        if(await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ReferralBaseProof SET AcceptedAt=coalesce(AcceptedAt,clock_timestamp()) WHERE OrderId=@Id AND ProofKey=@proofKey
            """,new{order.Id,proofKey},tx,cancellationToken:ct))!=1)
            throw ReferralConflict("请核对本单实际的引荐服务凭据。");
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"AcceptIntroduction",buyer,null,new{proofKey},ct);
        await tx.CommitAsync(ct);
        return proofKey;
    }

    private static async Task<ReferralQuoteView> ReadReferralQuoteAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct,bool locked=false)=>
        await db.QuerySingleOrDefaultAsync<ReferralQuoteView>(new CommandDefinition($"""
            SELECT {ReferralQuoteColumns} FROM dbo.ReferralQuote WHERE QuoteKey=@key
            """+(locked?" FOR UPDATE":""),new{key},tx,cancellationToken:ct))??throw ReferralMissing();

    private static async Task<ReferralPayment> ReadReferralPaymentAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<ReferralPayment>(new CommandDefinition("""
            SELECT o.Id,p.QuoteKey,p.Kind,p.State,o.PayableAmount AS Amount,
                (o.OrderStatus IN (2,6) AND o.PaymentStatus=2 AND o.ConfirmedPaidAmount=o.PayableAmount AND o.RefundedAmount=0) AS Paid
            FROM dbo.ReferralPayment p JOIN dbo.ShopOrder o ON o.Id=p.OrderId WHERE o.ShopOrderKey=@key
            """,new{key},tx,cancellationToken:ct))??throw ReferralMissing();

    private static Task<ReferralProof?> ReadReferralProofAsync(NpgsqlConnection db,NpgsqlTransaction tx,long id,CancellationToken ct)=>
        db.QuerySingleOrDefaultAsync<ReferralProof>(new CommandDefinition("""
            SELECT ProofKey,Statement,AcceptedAt FROM dbo.ReferralBaseProof WHERE OrderId=@id
            """,new{id},tx,cancellationToken:ct));

    private static Task<bool> ReferralOrderExistsAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,string kind,CancellationToken ct)=>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ReferralPayment WHERE QuoteKey=@key AND Kind=@kind)
            """,new{key,kind},tx,cancellationToken:ct));

    private static Task<bool> ReferralDisputedAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid quoteKey,CancellationToken ct)=>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ReferralPayment p JOIN dbo.HostedOrderDispute d ON d.OrderId=p.OrderId
                WHERE p.QuoteKey=@quoteKey AND (d.Decision IS NULL OR d.ApprovedRefund>0 AND d.RefundKey IS NULL))
            """,new{quoteKey},tx,cancellationToken:ct));

    internal static Task VoidPendingReferralPaymentsAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        db.ExecuteAsync(new CommandDefinition("""
            WITH cancelled AS (
                UPDATE dbo.ShopOrder o SET OrderStatus=4,UpdatedOnUtc=clock_timestamp(),RowVersion=RowVersion+1
                FROM dbo.ReferralPayment p WHERE p.OrderId=o.Id AND p.QuoteKey=@key AND o.OrderStatus=1 AND o.PaymentStatus=0
                RETURNING o.Id
            )
            UPDATE dbo.ReferralPayment p SET State='Voided' FROM cancelled c WHERE p.OrderId=c.Id
            """,new{key},tx,cancellationToken:ct));

    private static ReferralAuthorization ReferralGrant(ReferralQuoteView quote)=>new(quote.QuoteKey,quote.Category,quote.Buyer,quote.Worker,
        quote.SubjectReference,quote.Scope,quote.ResultUntil,quote.AuthorizedAt,quote.RevokedAt);
    private static bool ReferralPrice(decimal amount)=>amount is >0 and <=1000000 && decimal.Round(amount,2)==amount;
    private static string NormalizeReferralReference(string? reference)=>
        string.Concat(CleaningText(reference,160).Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c))).ToUpperInvariant();
    private static ShopRegistrationException ReferralMissing()=>new("找不到本人可办理的引荐约定或订单。",404);
    private static ShopRegistrationException ReferralConflict(string message)=>new(message,409);
    private sealed record ReferralPayment(long Id,Guid QuoteKey,string Kind,string State,decimal Amount,bool Paid);
}
