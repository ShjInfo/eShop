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
        if (order.Category is not ("S20" or "S23") || !worker && order.Buyer != actor)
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
        var files = (await db.QueryAsync<ServiceFileKey>(new CommandDefinition(
            "SELECT Kind,FileKey FROM dbo.OccasionDelegationFile WHERE OrderId=@Id", new { order.Id }, tx, cancellationToken: ct)))
            .ToDictionary(file => file.Kind, file => (Guid?)file.FileKey);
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
            details.Add(new(line.LineKey, line.CurrentTerms, handoff?.HandoffKey, handoff?.ConfirmedAt is not null,
                handoff?.WorkKey is not null, photo, line.ProofKey, evidence, line.AcceptedAt.HasValue));
        }
        var material = files.GetValueOrDefault("material");
        var workerCanReadMaterial = paid > 0 && order.State == "Open" && !disputed && now.UtcDateTime <= authorization
            && now.UtcDateTime <= order.DueAt && details.Any(line => line.Confirmed);
        return new(key, order.Category, paid, order.State, disputed, order.DueAt, authorization,
            material.HasValue, !worker || workerCanReadMaterial ? material : null, files.GetValueOrDefault("receipt"), details.ToArray());
    }

    private sealed record ServiceFileKey(string Kind, Guid FileKey);
}
