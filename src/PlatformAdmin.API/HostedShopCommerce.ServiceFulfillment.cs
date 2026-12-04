using Dapper;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal async Task<ServiceFulfillmentOrder> ReadServiceFulfillmentAsync(Guid key, Guid actor, bool worker,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var order = await ReadOccasionOrderCoreAsync(db, tx, key, ct);
        if (order.Category is not ("S20" or "S21" or "S23" or "S27") || !worker && order.Buyer != actor)
            throw OccasionMissing();

        var lines = await ReadOccasionOrderLinesAsync(db, tx, order.Id, ct);
        if (worker)
        {
            lines = lines.Where(line => line.CurrentWorker == actor).ToArray();
            if (lines.Length == 0) throw OccasionMissing();
            await RequireCrewWorkerAsync(db, tx, actor, await CrewOwnerAsync(db, tx, ct), ct);
        }

        var paid = await db.ExecuteScalarAsync<decimal>(new CommandDefinition(
            "SELECT ConfirmedPaidAmount FROM dbo.ShopOrder WHERE Id=@Id", new { order.Id }, tx, cancellationToken: ct));
        var disputed = await EventDisputedAsync(db, tx, order.Id, ct);
        var authorization = await DelegationDeadlineAsync(db, tx, order, ct);
        var care = order.Category == "S21";
        var approved = care ? await db.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
            "SELECT ApprovedAt FROM dbo.OccasionQuote WHERE QuoteKey=@QuoteKey", new { order.QuoteKey }, tx, cancellationToken: ct)) : null;
        var files = (await db.QueryAsync<ServiceFileKey>(new CommandDefinition(
            "SELECT Kind,FileKey FROM dbo.OccasionDelegationFile WHERE OrderId=@Id", new { order.Id }, tx, cancellationToken: ct)))
            .ToDictionary(file => file.Kind, file => (Guid?)file.FileKey);
        var boarding = order.Category == "S27";
        var custody = boarding && await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.OccasionBoardingCustody WHERE OrderId=@Id)",
            new { order.Id }, tx, cancellationToken: ct)) ? await ReadBoardingCustodyCoreAsync(db, tx, order.Id, ct) : null;
        var pickup = custody is null ? null : await db.QuerySingleOrDefaultAsync<BoardingPickupView>(new CommandDefinition("""
            SELECT AuthorizationKey,DelegatePersonId,AuthorizedUntil FROM dbo.OccasionBoardingPickupAuthorization
            WHERE OrderId=@Id AND RevokedAt IS NULL
            """, new { order.Id }, tx, cancellationToken: ct));
        var boardingView = custody is null ? null : new ServiceBoardingView(custody.PetKey, custody.Scope, custody.IntakeKey,
            custody.IntakeCondition, custody.IntakeEvidenceKey, custody.IntakeConfirmedAt.HasValue, custody.ReturnKey,
            custody.ReturnCondition, custody.ReturnEvidenceKey, custody.ReturnConfirmedAt.HasValue,
            custody.ReturnPickupAuthorizationKey, pickup?.AuthorizationKey, pickup is not null && pickup.AuthorizedUntil > now.UtcDateTime,
            custody.HasIntakePhoto, custody.HasReturnPhoto);
        var details = new List<ServiceFulfillmentLine>();
        foreach (var line in lines)
        {
            var handoff = await ReadSampleHandoffAsync(db, tx, line.OrderItemId, ct);
            var evidence = line.ProofKey.HasValue
                ? await db.ExecuteScalarAsync<string?>(new CommandDefinition(
                    "SELECT Evidence FROM dbo.OccasionOrderLine WHERE OrderItemId=@OrderItemId", new { line.OrderItemId }, tx, cancellationToken: ct))
                : null;
            var photo = order.Category == "S23" ? await db.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "SELECT PhotoKey FROM dbo.OccasionInspectionPhoto WHERE OrderItemId=@OrderItemId",
                new { line.OrderItemId }, tx, cancellationToken: ct)) : null;
            var inVisit = care && now.UtcDateTime >= line.StartsAt && now.UtcDateTime < line.EndsAt;
            var canReportCare = care && handoff is not null && now.UtcDateTime >= handoff.HandoffAt + (line.EndsAt - line.StartsAt)
                && now.UtcDateTime <= order.DueAt;
            var canReportBoarding = custody?.IntakeConfirmedAt is {} intake && intake <= line.StartsAt
                && line.EndsAt <= now.UtcDateTime && (custody.ReturnOfferedAt is null || line.EndsAt <= custody.ReturnOfferedAt);
            details.Add(new(line.LineKey, line.CurrentTerms, handoff?.HandoffKey, handoff?.ConfirmedAt is not null,
                handoff?.WorkKey is not null, photo, line.ProofKey, evidence, line.AcceptedAt.HasValue, line.StartsAt, line.EndsAt,
                care && approved.HasValue && paid > 0 && order.State == "Open" && (!worker || inVisit && !disputed),
                inVisit, canReportCare || canReportBoarding));
        }
        var material = files.GetValueOrDefault("material");
        var workerCanReadMaterial = paid > 0 && order.State == "Open" && !disputed && now.UtcDateTime <= authorization
            && now.UtcDateTime <= order.DueAt && details.Any(line => line.Confirmed);
        return new(key, order.Category, paid, order.State, disputed, order.DueAt, authorization,
            material.HasValue, !worker || workerCanReadMaterial ? material : null, files.GetValueOrDefault("receipt"), details.ToArray(), approved,
            boardingView, boarding && now.UtcDateTime <= lines[0].StartsAt, boarding && BoardingIntakeWindow(lines[0], now),
            lines.Any(line=>IsOccasionSupplementLine(line.Kind)));
    }

    private sealed record ServiceFileKey(string Kind, Guid FileKey);
}
