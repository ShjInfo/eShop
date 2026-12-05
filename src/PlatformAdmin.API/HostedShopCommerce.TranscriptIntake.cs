using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal async Task<TranscriptIntakePlan> ReadTranscriptIntakePlanAsync(Guid draftKey,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var draft=await ReadSampleServiceDraftAsync(db,tx,draftKey,"S22",ct);
        return new(draft.Title,SamplePrice(draft,"unit_fee"),SampleCount(draft,"batches"));
    }

    internal async Task<TranscriptIntakeState> UploadTranscriptAsync(Guid draftKey,Guid buyer,Guid? configuredWorker,TranscriptUpload input,
        DateTimeOffset now,IDataProtectionProvider protection,CancellationToken ct)
    {
        if(!input.Consent || input.AuthorizationHours is <1 or >720)
            throw new ShopRegistrationException("请确认原录音授权并选择有效期。",400);
        Guid worker;
        await using(var db=await OpenAsync(ct))
        await using(var tx=await db.BeginTransactionAsync(ct))
            worker=configuredWorker??await CrewOwnerAsync(db,tx,ct);
        var submitted=await SubmitDocumentRequestAsync(buyer,new(input.RequestKey,"S22",worker,input.Scope,
            now.AddHours(input.AuthorizationHours),new("audio/wav",input.Audio),draftKey),now,protection,ct);
        return new(submitted.RequestKey,submitted.AudioSeconds!.Value,submitted.AccessUntil,null,null,false,[],null,false);
    }

    internal async Task<TranscriptIntakeState> ReadTranscriptIntakeAsync(Guid draftKey,Guid requestKey,Guid buyer,DateTimeOffset now,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var request=await db.QuerySingleOrDefaultAsync<TranscriptIntakeRow>(new CommandDefinition("""
            SELECT r.AudioSeconds,r.AccessUntil,r.SourcePurgedAt,q.QuoteKey,q.ApprovedAt,o.ShopOrderKey AS OrderKey
            FROM dbo.DocumentServiceRequest r
            LEFT JOIN LATERAL (SELECT QuoteKey,ApprovedAt FROM dbo.DocumentServiceQuote WHERE RequestKey=r.RequestKey
                ORDER BY Revision DESC LIMIT 1) q ON true
            LEFT JOIN dbo.DocumentServiceOrder a ON a.QuoteKey=q.QuoteKey
            LEFT JOIN dbo.ShopOrder o ON o.Id=a.OrderId
            WHERE r.RequestKey=@requestKey AND r.Buyer=@buyer AND r.DraftKey=@draftKey AND r.Category='S22'
            """,new{draftKey,requestKey,buyer},tx,cancellationToken:ct))??throw DocumentMissing();
        var quote=request.QuoteKey is { } quoteKey?await ReadDocumentQuoteCoreAsync(db,tx,quoteKey,ct):null;
        var batches=quote?.Lines.Select(line=>new TranscriptQuotedBatch(line.Pricing=="BySecond"?line.Units:line.Units*60,
            line.Amount,line.Terms)).ToArray()??[];
        return new(requestKey,request.AudioSeconds,request.AccessUntil,quote?.QuoteKey,quote?.Total,
            request.ApprovedAt.HasValue,batches,request.OrderKey,now.UtcDateTime>=request.AccessUntil||request.SourcePurgedAt.HasValue);
    }

    private sealed record TranscriptIntakeRow(int AudioSeconds,DateTime AccessUntil,DateTime? SourcePurgedAt,Guid? QuoteKey,
        DateTime? ApprovedAt,Guid? OrderKey);
}
