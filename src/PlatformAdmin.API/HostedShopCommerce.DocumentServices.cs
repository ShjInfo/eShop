using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record DocumentRequestInput(Guid RequestKey,string Category,Guid Worker,string Scope,DateTimeOffset AccessUntil,
    DocumentFileInput Source,Guid? DraftKey=null);
internal sealed record DocumentFileInput(string Format,string Text);
internal sealed record DocumentAsset(Guid Key,string Digest,string Format,string Text);
internal sealed record DocumentRequestView(Guid RequestKey,string Category,string Scope,Guid Worker,Guid SourceKey,string SourceDigest,
    int CharacterCount,DateTime AccessUntil,int? AudioMinutes,int? AudioSeconds);
internal sealed record DocumentProviderInput(Guid Worker,string EvidenceReference,DateTimeOffset ApprovedUntil,bool Active);
internal sealed record DocumentProvider(Guid Worker,Guid ApprovalKey,DateTime ApprovedUntil,bool Active);
internal sealed record DocumentQuoteInput(Guid QuoteKey,DateTimeOffset DueAt,DocumentLineInput[] Lines);
internal sealed record DocumentLineInput(string Kind,string Terms,string Pricing,decimal UnitPrice,int RevisionLimit,int? Units=null);
internal sealed record DocumentQuoteLine(Guid LineKey,string Kind,string Terms,string Pricing,decimal UnitPrice,int Units,decimal Amount,
    int RevisionLimit);
internal sealed record DocumentQuoteView(Guid QuoteKey,Guid RequestKey,int Revision,DateTime DueAt,DateTime? ApprovedAt,
    DocumentQuoteLine[] Lines)
{
    public decimal Total=>Lines.Sum(line=>line.Amount);
}
internal sealed record DocumentQuoteApproval(decimal ExpectedTotal);
internal sealed record DocumentCheckout(Guid RequestId,decimal ExpectedTotal);

public sealed partial class HostedShopCommerce
{
    private const string DocumentRequestColumns="RequestKey,Category,Buyer,Worker,Scope,SourceKey,SourceDigest,CharacterCount,AccessUntil,RevokedAt,AudioMinutes,AudioSeconds,TranscriptBatches,TranscriptUnitPrice";
    private static readonly UTF8Encoding DocumentUtf8=new(false,true);

    internal async Task<DocumentProvider> ReviewDocumentProviderAsync(Guid reviewer,DocumentProviderInput input,DateTimeOffset now,CancellationToken ct)
    {
        if(input.Worker==Guid.Empty || input.Worker==reviewer || (input.Active && input.ApprovedUntil<=now))
            throw new ShopRegistrationException("请填写有独立核验的人员及有效期。",400);
        var reference=CleaningText(input.EvidenceReference,240);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        await RequireCrewWorkerAsync(db,tx,input.Worker,await CrewOwnerAsync(db,tx,ct),ct);
        var provider=await db.QuerySingleAsync<DocumentProvider>(new CommandDefinition("""
            INSERT INTO dbo.DocumentServiceProvider(Worker,Category,ApprovalKey,EvidenceReference,ApprovedUntil,Active,ReviewedBy)
            VALUES(@Worker,'S08',@key,@reference,@expiry,@Active,@reviewer)
            ON CONFLICT(Worker,Category) DO UPDATE SET ApprovalKey=EXCLUDED.ApprovalKey,EvidenceReference=EXCLUDED.EvidenceReference,
                ApprovedUntil=EXCLUDED.ApprovedUntil,Active=EXCLUDED.Active,ReviewedBy=EXCLUDED.ReviewedBy
            RETURNING Worker,ApprovalKey,ApprovedUntil,Active
            """,new{input.Worker,key=Guid.NewGuid(),reference,expiry=input.ApprovedUntil.UtcDateTime,input.Active,reviewer},
            tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"DocumentServiceProvider",provider.ApprovalKey,"Review",reviewer,null,new{provider,reference},ct);
        await tx.CommitAsync(ct);
        return provider;
    }

    internal async Task<DocumentRequestView> SubmitDocumentRequestAsync(Guid buyer,DocumentRequestInput input,DateTimeOffset now,
        IDataProtectionProvider protection,CancellationToken ct)
    {
        var scope=CleaningText(input.Scope,500);
        if(input.RequestKey==Guid.Empty || input.Worker==Guid.Empty || input.Worker==buyer || input.Category is not ("S08" or "S09" or "S10" or "S22")
            || (input.Category=="S22")!=input.DraftKey.HasValue
            || input.AccessUntil<=now || input.AccessUntil>now.AddDays(30))
            throw new ShopRegistrationException("请明确类目、受托人员及不超过 30 天的材料授权。",400);
        var audio=input.Category=="S22";
        var (bytes,seconds)=audio?TranscriptAudio(input.Source):(WrittenDocument(input.Source),0);
        int? minutes=audio && seconds%60==0?seconds/60:null;
        var digest=Convert.ToHexStringLower(SHA256.HashData(bytes));
        var units=audio?0:input.Source.Text.EnumerateRunes().Count(Rune.IsLetterOrDigit);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        await RequireDocumentProviderAsync(db,tx,input.Category,input.Worker,now.UtcDateTime,ct);
        var draft=audio?await ReadSampleServiceDraftAsync(db,tx,input.DraftKey!.Value,"S22",ct):null;
        int? batches=draft is null?null:SampleCount(draft,"batches");
        decimal? rate=draft is null?null:SamplePrice(draft,"unit_fee");
        if(draft is not null)
        {
            if(draft.Fields["billing"]!="音频分钟" || SampleCount(draft,"quantity")!=(seconds+59)/60 || batches is <1 or >3 || batches>seconds
                || rate is <=0 or >100000)
                throw DocumentConflict("请按试单草稿核对预计分钟数（不足一分钟按下一档核对，成交仍按秒）、可交付批次与单价。");
            scope+=$"\n材料约定：{draft.Fields["access"]}\n交付：{draft.Fields["delivery"]}\n验收：{draft.Fields["acceptance"]}";
        }
        var sourceKey=Guid.NewGuid();
        var protector=await DocumentProtectionAsync(db,tx,protection,input.RequestKey,sourceKey,ct);
        var result=await db.QuerySingleOrDefaultAsync<DocumentRequestView>(new CommandDefinition("""
            INSERT INTO dbo.DocumentServiceRequest(RequestKey,Category,Buyer,Worker,Scope,SourceKey,SourceData,SourceDigest,CharacterCount,AccessUntil,
                DraftKey,DraftRevision,AudioMinutes,AudioSeconds,TranscriptBatches,TranscriptUnitPrice)
            VALUES(@RequestKey,@Category,@buyer,@Worker,@scope,@sourceKey,@payload,@digest,@units,@until,@DraftKey,@revision,@minutes,@audioSeconds,@batches,@rate)
            ON CONFLICT DO NOTHING
            RETURNING RequestKey,Category,Scope,Worker,SourceKey,SourceDigest,CharacterCount,AccessUntil,AudioMinutes,AudioSeconds
            """,new{input.RequestKey,input.Category,buyer,input.Worker,scope,sourceKey,payload=protector.Protect(bytes),digest,units,
                until=input.AccessUntil.UtcDateTime,input.DraftKey,revision=draft?.Revision,minutes,audioSeconds=audio?(int?)seconds:null,batches,rate},tx,cancellationToken:ct))
            ?? throw DocumentConflict("需求编号已使用。");
        await ShopAuditWriter.WriteAsync(db,tx,"DocumentServiceRequest",input.RequestKey,"AuthorizeSource",buyer,null,
            new{input.Worker,sourceKey,digest,input.AccessUntil,input.DraftKey,revision=draft?.Revision,minutes,audioSeconds=audio?(int?)seconds:null,batches,rate},ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<DocumentAsset> ReadDocumentSourceAsync(Guid requestKey,Guid actor,DateTimeOffset now,IDataProtectionProvider protection,
        CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var request=await ReadDocumentRequestAsync(db,tx,requestKey,ct);
        if(request.Category=="S22" && request.AccessUntil<=now.UtcDateTime) throw DocumentMissing();
        if(actor!=request.Buyer)
        {
            if(actor!=request.Worker || !request.CanShare(now)) throw DocumentMissing();
            await RequireDocumentProviderAsync(db,tx,request.Category,actor,now.UtcDateTime,ct);
        }
        var payload=await db.ExecuteScalarAsync<byte[]>(new CommandDefinition("""
            SELECT SourceData FROM dbo.DocumentServiceRequest WHERE RequestKey=@requestKey
            """,new{requestKey},tx,cancellationToken:ct));
        var result=await OpenDocumentAssetAsync(db,tx,protection,requestKey,request.SourceKey,request.SourceDigest,payload??throw DocumentMissing(),ct,
            request.Category=="S22"?"audio/wav":"text/plain");
        await ShopAuditWriter.WriteAsync(db,tx,"DocumentServiceRequest",requestKey,"ReadSource",actor,null,new{request.SourceKey},ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<Guid> RevokeDocumentSourceAsync(Guid requestKey,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var request=await ReadDocumentRequestAsync(db,tx,requestKey,ct);
        if(actor!=request.Buyer) throw DocumentMissing();
        if(request.RevokedAt is null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.DocumentServiceRequest SET RevokedAt=clock_timestamp() WHERE RequestKey=@requestKey
                """,new{requestKey},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"DocumentServiceRequest",requestKey,"RevokeSource",actor,null,new{request.SourceKey},ct);
        }
        await tx.CommitAsync(ct);
        return requestKey;
    }

    internal async Task<DocumentQuoteView> PublishDocumentQuoteAsync(Guid requestKey,Guid actor,DocumentQuoteInput input,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var request=await ReadDocumentRequestAsync(db,tx,requestKey,ct);
        if(actor!=request.Worker || !request.CanShare(now)) throw DocumentMissing();
        if(input.QuoteKey==Guid.Empty || input.DueAt<=now || input.DueAt.UtcDateTime>request.AccessUntil)
            throw new ShopRegistrationException("成果截止时间须落在客户授权期内。",400);
        ValidateDocumentTerms(request,input.Lines);
        var approval=await RequireDocumentProviderAsync(db,tx,request.Category,actor,input.DueAt.UtcDateTime,ct);
        var revision=await db.ExecuteScalarAsync<int?>(new CommandDefinition("""
            SELECT coalesce(max(Revision),0)+1 FROM dbo.DocumentServiceQuote WHERE RequestKey=@requestKey
            HAVING NOT coalesce(bool_or(ApprovedAt IS NOT NULL),false)
            """,new{requestKey},tx,cancellationToken:ct)) ?? throw DocumentConflict("客户已确认成交报价，无法再覆盖该需求的报价条款。");
        if(await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.DocumentServiceQuote(QuoteKey,RequestKey,Revision,DueAt,ProviderApprovalKey)
            VALUES(@QuoteKey,@requestKey,@revision,@due,@approval) ON CONFLICT DO NOTHING
            """,new{input.QuoteKey,requestKey,revision,due=input.DueAt.UtcDateTime,approval},tx,cancellationToken:ct))!=1)
            throw DocumentConflict("报价编号已使用。");
        var secondOffset=0;
        foreach(var line in input.Lines.OrderBy(line=>line.Kind,StringComparer.Ordinal))
        {
            var terms=CleaningText(line.Terms,600);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.DocumentServiceQuoteLine(LineKey,QuoteKey,Kind,Terms,Pricing,UnitPrice,Units,RevisionLimit,SecondOffset)
                VALUES(@lineKey,@QuoteKey,@Kind,@terms,@Pricing,@UnitPrice,@units,@RevisionLimit,@offset)
                """,new{lineKey=Guid.NewGuid(),input.QuoteKey,line.Kind,terms,line.Pricing,line.UnitPrice,
                    units=line.Units??(line.Pricing=="Fixed"?1:request.CharacterCount),line.RevisionLimit,offset=line.Pricing=="BySecond"?secondOffset:0},tx,cancellationToken:ct));
            if(line.Pricing=="BySecond") secondOffset+=line.Units!.Value;
        }
        var quote=await ReadDocumentQuoteCoreAsync(db,tx,input.QuoteKey,ct);
        await ShopAuditWriter.WriteAsync(db,tx,"DocumentServiceQuote",input.QuoteKey,"Publish",actor,null,
            new{quote.RequestKey,quote.Revision,quote.DueAt,quote.Total,lines=quote.Lines.Select(l=>new{l.LineKey,l.Kind,l.Amount,l.RevisionLimit})},ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    private static async Task<ListingTrialOffer> ReadTranscriptListingOfferAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid draftKey,string title,Guid key,Guid buyer,CancellationToken ct)
    {
        var revision=await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            SELECT r.DraftRevision FROM dbo.DocumentServiceQuote q JOIN dbo.DocumentServiceRequest r ON r.RequestKey=q.RequestKey
            WHERE q.QuoteKey=@key AND r.DraftKey=@draftKey AND r.Category='S22' AND r.Buyer=@buyer
            """,new{key,draftKey,buyer},tx,cancellationToken:ct)) ?? throw DocumentMissing();
        var quote=await ReadDocumentQuoteCoreAsync(db,tx,key,ct);
        var terms=string.Join("\n\n",quote.Lines.Select(line=>$"{line.Terms}\n{TranscriptDuration(line.Units,line.Pricing=="BySecond")} × ¥{line.UnitPrice:F2}{(line.Pricing=="BySecond"?"/分钟":"")} = ¥{line.Amount:F2}"));
        terms+="\n\n按已确认的录音时长计费，分批提交书面转写稿，由客户逐批验收。授权期内仅客户和受托人可读取原录音，受托权限可提前撤销。到期后原录音停止读取并清理，成交和交付凭据继续保留。";
        return new(draftKey,title,revision,quote.Total,terms,null,key);
    }

    internal async Task<DocumentQuoteView> ReadDocumentQuoteAsync(Guid key,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var quote=await ReadDocumentQuoteCoreAsync(db,tx,key,ct);
        var request=await ReadDocumentRequestAsync(db,tx,quote.RequestKey,ct,false);
        if(actor!=request.Buyer && actor!=request.Worker) throw DocumentMissing();
        if(actor==request.Worker) await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<DocumentQuoteView> ApproveDocumentQuoteAsync(Guid key,Guid buyer,DocumentQuoteApproval input,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var quote=await ReadDocumentQuoteCoreAsync(db,tx,key,ct);
        var request=await ReadDocumentRequestAsync(db,tx,quote.RequestKey,ct);
        if(request.Buyer!=buyer) throw DocumentMissing();
        if(quote.Total!=input.ExpectedTotal) throw DocumentConflict("请核对报价总额。");
        quote=await ReadDocumentQuoteCoreAsync(db,tx,key,ct);
        if(quote.ApprovedAt is null)
        {
            await RequireDocumentOrderableAsync(db,tx,request,quote,now,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.DocumentServiceQuote SET ApprovedAt=clock_timestamp() WHERE QuoteKey=@key
                """,new{key},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"DocumentServiceQuote",key,"Approve",buyer,null,new{quote.Revision,quote.Total},ct);
            quote=await ReadDocumentQuoteCoreAsync(db,tx,key,ct);
        }
        await tx.CommitAsync(ct);
        return quote;
    }

    internal async Task<StoreOrder> CheckoutDocumentAsync(Guid key,Guid buyer,string subject,DocumentCheckout input,DateTimeOffset now,CancellationToken ct)
    {
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{operation="DocumentServiceCheckout",key,input}));
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        if(!await StocklessCheckoutReplayAsync(db,tx,input.RequestId,subject,hash,ct))
        {
            var quote=await ReadDocumentQuoteCoreAsync(db,tx,key,ct);
            var request=await ReadDocumentRequestAsync(db,tx,quote.RequestKey,ct);
            if(request.Buyer!=buyer) throw DocumentMissing();
            quote=await ReadDocumentQuoteCoreAsync(db,tx,key,ct);
            if(quote.ApprovedAt is null || quote.Total!=input.ExpectedTotal || await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.DocumentServiceOrder WHERE QuoteKey=@key)
                """,new{key},tx,cancellationToken:ct)))
                throw DocumentConflict("仅可购买本人已确认且尚未成交的锁价报价。");
            await RequireDocumentOrderableAsync(db,tx,request,quote,now,ct);
            var id=await InsertStocklessOrderHeaderAsync(db,tx,input.RequestId,subject,buyer,quote.Total,hash,ct);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopOrder SET StockPaymentDeadline=least(StockPaymentDeadline,@DueAt) WHERE Id=@id;
                INSERT INTO dbo.DocumentServiceOrder(OrderId,QuoteKey) VALUES(@id,@key);
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,Quantity,UnitPrice,LineTotal,TrackInventorySnapshot,NetPaidAllocation)
                SELECT @id,LineKey,
                    CASE Kind WHEN 'RiskChecklist' THEN '风险清单' WHEN 'WrittenOpinion' THEN '书面审阅意见' WHEN 'Translation' THEN '书面译稿'
                        WHEN 'Glossary' THEN '术语表' WHEN 'MaterialIndex' THEN '归档目录' WHEN 'OrganizationSummary' THEN '整理摘要'
                        WHEN 'Transcript1' THEN '录音转写第 1 批' WHEN 'Transcript2' THEN '录音转写第 2 批'
                        WHEN 'Transcript3' THEN '录音转写第 3 批' ELSE '校对成果' END,1,Amount,Amount,false,Amount
                FROM dbo.DocumentServiceQuoteLine WHERE QuoteKey=@key;
                INSERT INTO dbo.DocumentServiceLineState(LineKey,OrderId)
                SELECT LineKey,@id FROM dbo.DocumentServiceQuoteLine WHERE QuoteKey=@key
                """,new{id,key,quote.DueAt},tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",input.RequestId,"DocumentServiceCheckout",buyer,null,
                new{quote.QuoteKey,quote.Revision,quote.Total,request.SourceDigest},ct);
        }
        var order=await ReadOrderAsync(db,tx,subject,input.RequestId,ct);
        await tx.CommitAsync(ct);
        return order!;
    }

    private static async Task<DocumentRequest> ReadDocumentRequestAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid requestKey,
        CancellationToken ct,bool locked=true)=>
        await db.QuerySingleOrDefaultAsync<DocumentRequest>(new CommandDefinition($"""
            SELECT {DocumentRequestColumns} FROM dbo.DocumentServiceRequest WHERE RequestKey=@requestKey
            """+(locked?" FOR UPDATE":""),new{requestKey},tx,cancellationToken:ct))??throw DocumentMissing();

    private static async Task<DocumentQuoteView> ReadDocumentQuoteCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)
    {
        var quote=await db.QuerySingleOrDefaultAsync<DocumentQuoteHeader>(new CommandDefinition("""
            SELECT QuoteKey,RequestKey,Revision,DueAt,ApprovedAt FROM dbo.DocumentServiceQuote WHERE QuoteKey=@key
            """,new{key},tx,cancellationToken:ct))??throw DocumentMissing();
        var lines=await db.QueryAsync<DocumentQuoteLine>(new CommandDefinition("""
            SELECT LineKey,Kind,Terms,Pricing,UnitPrice,Units,Amount,RevisionLimit FROM dbo.DocumentServiceQuoteLine
            WHERE QuoteKey=@key ORDER BY Kind
            """,new{key},tx,cancellationToken:ct));
        return new(quote.QuoteKey,quote.RequestKey,quote.Revision,quote.DueAt,quote.ApprovedAt,lines.ToArray());
    }

    private static async Task RequireDocumentOrderableAsync(NpgsqlConnection db,NpgsqlTransaction tx,DocumentRequest request,
        DocumentQuoteView quote,DateTimeOffset now,CancellationToken ct)
    {
        if(!request.CanShare(now) || quote.DueAt<=now.UtcDateTime || await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.DocumentServiceQuote WHERE RequestKey=@RequestKey AND Revision>@Revision)
            """,new{request.RequestKey,quote.Revision},tx,cancellationToken:ct)))
            throw DocumentConflict("报价已更新、过期或材料授权已关闭，请核对最新条款。");
        await RequireDocumentProviderAsync(db,tx,request.Category,request.Worker,quote.DueAt,ct);
    }

    private static void ValidateDocumentTerms(DocumentRequest request,DocumentLineInput[]? lines)
    {
        if(lines is not {Length:>=1 and <=3} || lines.Any(l=>l is null) || lines.Select(l=>l.Kind).Distinct().Count()!=lines.Length
            || lines.Any(l=>l.UnitPrice is <=0 or >100000 || decimal.Round(l.UnitPrice,2)!=l.UnitPrice || l.RevisionLimit is <0 or >3
                || !ValidDocumentPricing(request,l)))
            throw new ShopRegistrationException("请逐项核对书面成果、计量、分项金额及修改次数。",400);
        var kinds=lines.Select(l=>l.Kind).ToHashSet(StringComparer.Ordinal);
        var matches=request.Category switch
        {
            "S08"=>kinds.SetEquals(["RiskChecklist","WrittenOpinion"]),
            "S09"=>kinds.Contains("Translation") && kinds.All(k=>k is "Translation" or "Glossary" or "Proofread"),
            "S10"=>kinds.SetEquals(["MaterialIndex","OrganizationSummary"]),
            "S22"=>kinds.SetEquals(Enumerable.Range(1,request.TranscriptBatches!.Value).Select(batch=>$"Transcript{batch}"))
                && lines.Select(l=>l.Pricing).Distinct().Count()==1
                && lines.Sum(l=>l.Units)==(lines[0].Pricing=="BySecond"?request.AudioSeconds:request.AudioMinutes),
            _=>false
        };
        if(!matches) throw new ShopRegistrationException("成果须对应所选服务类目。",400);
        if(lines[0].Pricing=="BySecond")
        {
            var elapsed=0;
            foreach(var line in lines.OrderBy(line=>line.Kind,StringComparer.Ordinal))
            {
                var previous=decimal.Round(line.UnitPrice*elapsed/60,2,MidpointRounding.AwayFromZero);
                elapsed+=line.Units!.Value;
                if(decimal.Round(line.UnitPrice*elapsed/60,2,MidpointRounding.AwayFromZero)<=previous)
                    throw new ShopRegistrationException("每批成交金额须至少为一分钱，请合并过短的批次。",400);
            }
        }
    }

    private static bool ValidDocumentPricing(DocumentRequest request,DocumentLineInput line)=>request.Category=="S22"
        ? line.UnitPrice==request.TranscriptUnitPrice
            && (line.Pricing=="ByMinute" && request.AudioMinutes.HasValue && line.Units is >0 and <=TranscriptMaxMinutes
                && line.UnitPrice*line.Units<=100000
                || line.Pricing=="BySecond" && line.Units is >0 and <=TranscriptMaxMinutes*60
                    && line.UnitPrice*line.Units/60<=100000)
        : line.Units is null && (line.Pricing=="Fixed" || line.Pricing=="ByCharacter" && request.Category=="S09" && line.Kind=="Translation"
            && request.CharacterCount>0 && line.UnitPrice*request.CharacterCount<=100000);

    private static async Task<Guid?> RequireDocumentProviderAsync(NpgsqlConnection db,NpgsqlTransaction tx,string category,Guid worker,
        DateTime expires,CancellationToken ct)
    {
        await RequireCrewWorkerAsync(db,tx,worker,await CrewOwnerAsync(db,tx,ct),ct);
        if(category!="S08") return null;
        return await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT ApprovalKey FROM dbo.DocumentServiceProvider WHERE Worker=@worker AND Category=@category
                AND Active AND ApprovedUntil>=@expires FOR SHARE
            """,new{worker,category,expires},tx,cancellationToken:ct))
            ?? throw DocumentConflict("合同审阅人员的准入未获核准或有效期不足。");
    }

    private static byte[] WrittenDocument(DocumentFileInput? file)
    {
        if(file?.Format=="text/plain" && file.Text is {Length:<=100000} && !string.IsNullOrWhiteSpace(file.Text)
            && !file.Text.Any(c=>char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            try
            {
                if(DocumentUtf8.GetByteCount(file.Text)<=128000) return DocumentUtf8.GetBytes(file.Text);
            }
            catch(EncoderFallbackException){ }
        }
        throw new ShopRegistrationException("请提交有效的 UTF-8 书面文件；口头说明不能作为成果。",400);
    }

    private static async Task<IDataProtector> DocumentProtectionAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        IDataProtectionProvider provider,Guid requestKey,Guid assetKey,CancellationToken ct)
    {
        var shop=await db.ExecuteScalarAsync<Guid>(new CommandDefinition("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1",
            transaction:tx,cancellationToken:ct));
        return provider.CreateProtector("HostedDocumentService.v1",shop.ToString("N"),requestKey.ToString("N"),assetKey.ToString("N"));
    }

    private static async Task<DocumentAsset> OpenDocumentAssetAsync(NpgsqlConnection db,NpgsqlTransaction tx,IDataProtectionProvider provider,
        Guid requestKey,Guid assetKey,string digest,byte[] payload,CancellationToken ct,string format="text/plain")
    {
        var protector=await DocumentProtectionAsync(db,tx,provider,requestKey,assetKey,ct);
        try
        {
            var bytes=protector.Unprotect(payload);
            try
            {
                if(Convert.ToHexStringLower(SHA256.HashData(bytes))!=digest)
                    throw new CryptographicException("Document digest mismatch.");
                return new(assetKey,digest,format,format=="audio/wav"?Convert.ToBase64String(bytes):DocumentUtf8.GetString(bytes));
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch(CryptographicException) { throw new ShopRegistrationException("文件当前无法校验，请联系平台维护。",503); }
    }

    private static ShopRegistrationException DocumentMissing()=>new("找不到本人获准读取或办理的文件服务记录。",404);
    private static ShopRegistrationException DocumentConflict(string message)=>new(message,409);
    private sealed record DocumentQuoteHeader(Guid QuoteKey,Guid RequestKey,int Revision,DateTime DueAt,DateTime? ApprovedAt);
    private sealed record DocumentRequest(Guid RequestKey,string Category,Guid Buyer,Guid Worker,string Scope,Guid SourceKey,string SourceDigest,
        int CharacterCount,DateTime AccessUntil,DateTime? RevokedAt,int? AudioMinutes,int? AudioSeconds,int? TranscriptBatches,decimal? TranscriptUnitPrice)
    {
        public bool CanShare(DateTimeOffset now)=>RevokedAt is null && AccessUntil>now.UtcDateTime;
    }
}
