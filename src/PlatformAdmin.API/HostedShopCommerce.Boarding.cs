using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record BoardingAuthorizationInput(Guid AuthorizationKey,Guid PetKey,string Scope,DateTimeOffset AuthorizedUntil);
internal sealed record BoardingTransferInput(Guid Key,Guid PetKey,string Condition,Guid EvidenceKey,Guid? PickupAuthorizationKey=null,
    string? PhotoMediaType=null,byte[]? PhotoContent=null);
internal sealed record BoardingDailyInput(Guid ProofKey,string Feeding,string Care,string Condition,Guid EvidenceKey);
internal sealed record BoardingCustodyView(Guid AuthorizationKey,Guid PetKey,string Scope,DateTime AuthorizedUntil,DateTime AuthorizedAt,
    Guid? IntakeKey,string? IntakeCondition,Guid? IntakeEvidenceKey,DateTime? IntakeOfferedAt,DateTime? IntakeConfirmedAt,
    Guid? ReturnKey,string? ReturnCondition,Guid? ReturnEvidenceKey,DateTime? ReturnOfferedAt,DateTime? ReturnConfirmedAt,
    Guid? ReturnPickupAuthorizationKey,Guid? ReturnConfirmedBy,bool HasIntakePhoto,bool HasReturnPhoto);

public sealed partial class HostedShopCommerce
{
    private static string BoardingListingTerms(OccasionQuoteView quote)
    {
        var days=quote.Lines.Select(line=>
            $"{line.Terms.Split('\n',2)[0]} · ¥{line.UnitPrice:F2}\n"
            +$"北京时间 {line.StartsAt.AddHours(8):yyyy-MM-dd HH:mm}–{line.EndsAt.AddHours(8):yyyy-MM-dd HH:mm}");
        var terms=string.Join('\n',quote.Lines[0].Terms.Split('\n').Skip(1));
        return $"连续 {quote.Lines.Length} 天 · 日价 ¥{quote.Lines[0].UnitPrice:F2}\n\n"
            +string.Join("\n\n",days)+$"\n\n{terms}\n代接须由客户提前授权，并由指定账号核对归还凭据。";
    }

    private static OccasionLine[] ValidateBoardingQuote(SampleDraft draft,DateTimeOffset due,OccasionLine[] lines)
    {
        var days=lines.OrderBy(line=>line.StartsAt).ToArray();
        if(days.Length!=SampleCount(draft,"days") || SampleCount(draft,"review_days")!=1
            || days.Any(line=>line.UnitPrice!=SamplePrice(draft,"daily_fee") || line.EndsAt-line.StartsAt!=TimeSpan.FromDays(1)
                || line.Worker!=days[0].Worker)
            || days.Skip(1).Where((line,index)=>line.StartsAt!=days[index].EndsAt).Any() || days[^1].EndsAt!=due.UtcDateTime)
            throw OccasionConflict("寄养报价须对应草稿日价、连续完整服务日、同一承办人及每日核对约定。");
        return days.Select((line,index)=>line with
        {
            Terms=$"第 {index+1} 个寄养日 / {line.Terms}\n范围：{draft.Fields["scope"]}\n授权：{draft.Fields["authorization"]}\n"
                +$"交接：{draft.Fields["handover"]}\n按已核对的完整寄养日计费，提前归还后按原成交分摊退还未履约款。"
        }).ToArray();
    }

    internal async Task<BoardingCustodyView> AuthorizeBoardingAsync(Guid key,Guid buyer,BoardingAuthorizationInput input,
        DateTimeOffset now,CancellationToken ct)
    {
        var scope=CleaningText(input.Scope,500);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        var first=await FirstBoardingDayAsync(db,tx,order,ct);
        if(input.AuthorizationKey==Guid.Empty || input.PetKey==Guid.Empty || input.AuthorizedUntil.UtcDateTime<order.DueAt
            || now.UtcDateTime>first.StartsAt || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("接管授权须在约定接收之前由本单客户确认，并覆盖整个寄养期。");
        if(await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionBoardingCustody(OrderId,AuthorizationKey,PetKey,Scope,AuthorizedUntil,AuthorizedAt)
            VALUES(@Id,@AuthorizationKey,@PetKey,@scope,@until,@at) ON CONFLICT DO NOTHING
            """,new{order.Id,input.AuthorizationKey,input.PetKey,scope,until=input.AuthorizedUntil.UtcDateTime,at=now.UtcDateTime},
            tx,cancellationToken:ct))!=1) throw OccasionConflict("本单接管授权已确认，或编号已使用。");
        var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"AuthorizeBoarding",buyer,null,
            new{input.AuthorizationKey,input.PetKey,input.AuthorizedUntil},ct);
        await tx.CommitAsync(ct);
        return custody;
    }

    internal async Task<BoardingCustodyView> OfferBoardingTransferAsync(Guid key,Guid actor,BoardingTransferInput input,
        DateTimeOffset now,bool returning,WitnessStorageProtection protection,CancellationToken ct)
    {
        var condition=CleaningText(input.Condition,900);
        if ((input.PhotoContent is not null || input.PhotoMediaType is not null) && !IsValidOccasionPhoto(input.PhotoMediaType, input.PhotoContent))
            throw new ShopRegistrationException("请上传不超过 4 MiB、像素尺寸有效的 JPEG 或 PNG 交接照片。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,null,ct);
        var first=await FirstBoardingDayAsync(db,tx,order,ct);
        if(first.CurrentWorker!=actor) throw OccasionMissing();
        await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        if(input.Key==Guid.Empty || input.EvidenceKey==Guid.Empty || input.PetKey!=custody.PetKey)
            throw OccasionConflict("交接记录须对应授权中的同一宠物，并附本次凭据编号。");
        if(returning)
        {
            if(custody.IntakeConfirmedAt is null || custody.ReturnKey is not null || input.EvidenceKey==custody.IntakeEvidenceKey)
                throw OccasionConflict("须核对已接管的宠物和独立归还凭据。");
            if(input.PickupAuthorizationKey is {} pickupKey && await ActiveBoardingPickupAsync(db,tx,order.Id,pickupKey,now,ct) is null)
                throw OccasionConflict("请核对本单仍有效的代接授权。");
            if (input.PickupAuthorizationKey is null && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.OccasionBoardingPickupAuthorization WHERE OrderId=@Id AND RevokedAt IS NULL)
                """, new { order.Id }, tx, cancellationToken: ct)))
                throw OccasionConflict("本单已有代接授权。请由客户撤销后再改为本人签收。");
        }
        else if(input.PickupAuthorizationKey.HasValue || custody.IntakeKey is not null || !BoardingIntakeWindow(first,now)
            || await EventDisputedAsync(db,tx,order.Id,ct))
            throw OccasionConflict("接管须在约定窗口核对原状，争议期间暂停新增接管。");
        if (input.PhotoContent is null && await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT BoardingPhotoRequired FROM dbo.OccasionQuote WHERE QuoteKey=@QuoteKey",
            new { order.QuoteKey }, tx, cancellationToken: ct)))
            throw OccasionConflict("请上传本次交接照片，再提交清单。");
        try
        {
            await db.ExecuteAsync(new CommandDefinition(returning?"""
                UPDATE dbo.OccasionBoardingCustody SET ReturnKey=@Key,ReturnCondition=@condition,
                    ReturnEvidenceKey=@EvidenceKey,ReturnOfferedAt=@at,ReturnPickupAuthorizationKey=@PickupAuthorizationKey WHERE OrderId=@Id
                """:"""
                UPDATE dbo.OccasionBoardingCustody SET IntakeKey=@Key,IntakeCondition=@condition,
                    IntakeEvidenceKey=@EvidenceKey,IntakeOfferedAt=@at WHERE OrderId=@Id
                """,new{order.Id,input.Key,input.EvidenceKey,input.PickupAuthorizationKey,condition,at=now.UtcDateTime},tx,cancellationToken:ct));
            if (input.PhotoContent is { } photo)
                await InsertBoardingPhotoAsync(db, tx, order.Id, key, actor, input, photo, returning, now, protection, ct);
        }
        catch(PostgresException error) when(error.SqlState==PostgresErrorCodes.UniqueViolation)
        {
            throw OccasionConflict("此交接记录编号已使用。");
        }
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,returning?"OfferBoardingReturn":"OfferBoardingIntake",actor,null,
            new{input.Key,input.PetKey,input.EvidenceKey,input.PickupAuthorizationKey},ct);
        var updated=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        await tx.CommitAsync(ct);
        return updated;
    }

    internal async Task<BoardingCustodyView> ConfirmBoardingTransferAsync(Guid key,Guid transferKey,Guid buyer,
        DateTimeOffset now,bool returning,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,buyer,ct);
        var first=await FirstBoardingDayAsync(db,tx,order,ct);
        var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        var expected=returning?custody.ReturnKey:custody.IntakeKey;
        var confirmed=returning?custody.ReturnConfirmedAt:custody.IntakeConfirmedAt;
        if(expected!=transferKey) throw OccasionConflict("须确认本单的同一份交接凭据。");
        if(returning && custody.ReturnPickupAuthorizationKey.HasValue)
            throw OccasionConflict("本次归还指定了代接人，请由该账号核对签收。");
        if(confirmed is null)
        {
            if(!returning && (!BoardingIntakeWindow(first,now) || await EventDisputedAsync(db,tx,order.Id,ct)))
                throw OccasionConflict("当前不能确认接管。");
            if(returning)
                await RecordBoardingReturnAsync(db,tx,key,order,custody,buyer,now,ct);
            else
            {
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.OccasionBoardingCustody SET IntakeConfirmedAt=@at WHERE OrderId=@Id
                    """,new{order.Id,at=now.UtcDateTime},tx,cancellationToken:ct));
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ConfirmBoardingIntake",buyer,null,new{transferKey,custody.PetKey},ct);
            }
            custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        }
        await tx.CommitAsync(ct);
        return custody;
    }

    internal async Task<BoardingCustodyView> ReadBoardingAsync(Guid key,Guid actor,CancellationToken ct,bool review=false)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var order=await ReadOccasionOrderCoreAsync(db,tx,key,ct);
        var first=await FirstBoardingDayAsync(db,tx,order,ct);
        if(review || actor!=first.CurrentWorker) await RequireOccasionReadAsync(db,tx,key,order.Buyer,actor,review,ct);
        else await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        await tx.CommitAsync(ct);
        return custody;
    }

    internal async Task<Guid> ReportBoardingDayAsync(Guid key,Guid lineKey,Guid actor,BoardingDailyInput input,DateTimeOffset now,CancellationToken ct)
    {
        if(input.ProofKey==Guid.Empty || input.EvidenceKey==Guid.Empty) throw OccasionConflict("请附本次照护记录和凭据编号。");
        var evidence=$"喂养：{CleaningText(input.Feeding,350)}\n照护：{CleaningText(input.Care,350)}\n状态：{CleaningText(input.Condition,350)}";
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        var order=await LockOccasionOrderAsync(db,tx,key,null,ct);
        var line=await RequiredOccasionLineAsync(db,tx,order.Id,lineKey,ct);
        if(order.Category!="S27" || line.CurrentWorker!=actor) throw OccasionMissing();
        await RequireCrewWorkerAsync(db,tx,actor,await CrewOwnerAsync(db,tx,ct),ct);
        var custody=await ReadBoardingCustodyCoreAsync(db,tx,order.Id,ct);
        if(custody.IntakeConfirmedAt is not {} intake || intake>line.StartsAt || line.EndsAt>now.UtcDateTime
            || line.EndsAt>custody.ReturnOfferedAt || line.ProofKey is not null)
            throw OccasionConflict("只能记录已确认接管后、实际归还前已经完成且未记录的整日照护。");
        try
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionOrderLine SET ProofKey=@ProofKey,UnitsDelivered=1,Evidence=@evidence,ReceiptReference=@receipt,
                    RecordedAt=clock_timestamp(),ReportedBy=@actor WHERE OrderItemId=@OrderItemId
                """,new{line.OrderItemId,input.ProofKey,evidence,receipt=input.EvidenceKey.ToString("D"),actor},tx,cancellationToken:ct));
        }
        catch(PostgresException error) when(error.SqlState==PostgresErrorCodes.UniqueViolation)
        {
            throw OccasionConflict("此每日照护记录编号已使用。");
        }
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ReportBoardingDay",actor,null,
            new{lineKey,input.ProofKey,input.EvidenceKey,line.StartsAt,line.EndsAt},ct);
        await tx.CommitAsync(ct);
        return input.ProofKey;
    }

    private static bool BoardingIntakeWindow(OccasionOrderLine first,DateTimeOffset now)=>
        now.UtcDateTime>=first.StartsAt.AddMinutes(-30) && now.UtcDateTime<=first.StartsAt;

    private static async Task<OccasionOrderLine> FirstBoardingDayAsync(NpgsqlConnection db,NpgsqlTransaction tx,OccasionOrderCore order,CancellationToken ct)
    {
        if(order.Category!="S27") throw OccasionMissing();
        return (await ReadOccasionOrderLinesAsync(db,tx,order.Id,ct))[0];
    }

    private static async Task<BoardingCustodyView> ReadBoardingCustodyCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,CancellationToken ct)=>
        await db.QuerySingleOrDefaultAsync<BoardingCustodyView>(new CommandDefinition("""
            SELECT AuthorizationKey,PetKey,Scope,AuthorizedUntil,AuthorizedAt,IntakeKey,IntakeCondition,IntakeEvidenceKey,
                IntakeOfferedAt,IntakeConfirmedAt,ReturnKey,ReturnCondition,ReturnEvidenceKey,ReturnOfferedAt,ReturnConfirmedAt,
                ReturnPickupAuthorizationKey,ReturnConfirmedBy,
                EXISTS (SELECT 1 FROM dbo.OccasionBoardingTransferPhoto p WHERE p.OrderId=c.OrderId AND p.TransferKey=c.IntakeKey) AS HasIntakePhoto,
                EXISTS (SELECT 1 FROM dbo.OccasionBoardingTransferPhoto p WHERE p.OrderId=c.OrderId AND p.TransferKey=c.ReturnKey) AS HasReturnPhoto
            FROM dbo.OccasionBoardingCustody c WHERE OrderId=@orderId
            """,new{orderId},tx,cancellationToken:ct))??throw OccasionConflict("该寄养订单尚未取得本单客户的接管授权。");

    private static async Task<DateTime> RequireBoardingReturnAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,CancellationToken ct)=>
        await db.ExecuteScalarAsync<DateTime?>(new CommandDefinition("""
            SELECT ReturnOfferedAt FROM dbo.OccasionBoardingCustody WHERE OrderId=@orderId AND ReturnConfirmedAt IS NOT NULL
            """,new{orderId},tx,cancellationToken:ct))??throw OccasionConflict("须先由双方确认归还凭据，寄养款继续保留。");
}
