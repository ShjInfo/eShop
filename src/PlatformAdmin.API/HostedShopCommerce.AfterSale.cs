using Dapper;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal async Task<OrderAfterSaleView> ReadOccasionAfterSaleAsync(Guid key, Guid actor, OrderAfterSaleRole role,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var order = await ReadOccasionOrderCoreAsync(db, tx, key, ct);
        if (!OrderAfterSale.Supports(order.Category) || role == OrderAfterSaleRole.Buyer && order.Buyer != actor)
            throw OccasionMissing();
        var boarding=order.Category=="S27";
        var dispute = await ReadDisputeViewAsync(db, tx, key, null, ct);
        if (role != OrderAfterSaleRole.Buyer && dispute is null) throw OccasionMissing();
        if (role == OrderAfterSaleRole.Reviewer)
            await RequireIndependentReviewerAsync(db, tx, await DisputeOrderAsync(db, tx, key, null, ct, lockRow:false), actor, ct);

        var funds = await db.QuerySingleAsync<AfterSaleFunds>(new CommandDefinition("""
            SELECT o.OrderNumber,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Prepaid,
                r.RefundKey,r.AppliedAt,q.BoardingPhotoRequired
            FROM dbo.ShopOrder o JOIN dbo.OccasionQuote q ON q.QuoteKey=@QuoteKey
            LEFT JOIN dbo.OccasionRefund r ON r.OrderId=o.Id AND r.DisputeId=@caseId
            WHERE o.Id=@Id
            """, new { order.Id, order.QuoteKey, caseId = dispute?.Id }, tx, cancellationToken: ct));
        var custody = boarding && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionBoardingCustody WHERE OrderId=@Id)
            """, new { order.Id }, tx, cancellationToken: ct))
            ? await ReadBoardingCustodyCoreAsync(db, tx, order.Id, ct) : null;
        if (role == OrderAfterSaleRole.Reviewer && custody?.ReturnConfirmedBy == actor)
            throw new ShopRegistrationException("归还签收人不能复核本单。",403);
        var photos = new List<AfterSalePhoto>(2);
        if (custody is { HasIntakePhoto: true, IntakeKey: { } intake }) photos.Add(new(intake, "接管原状照片"));
        if (custody is { HasReturnPhoto: true, ReturnKey: { } returned }) photos.Add(new(returned, "归还照片"));
        var lines = Array.Empty<AfterSaleLine>();
        if (role == OrderAfterSaleRole.Reviewer)
        {
            var posted = boarding ? await ReadPostedBoardingItemsAsync(db, tx, order.Id, ct) : [];
            var allocations = (await db.QueryAsync<(long Id, decimal Amount)>(new CommandDefinition("""
                SELECT Id,NetPaidAllocation FROM dbo.ShopOrderItem WHERE ShopOrderId=@Id
                """, new { order.Id }, tx, cancellationToken: ct))).ToDictionary(row => row.Id, row => row.Amount);
            lines = (await ReadOccasionOrderLinesAsync(db, tx, order.Id, ct)).Select(line => new AfterSaleLine(line.LineKey,
                line.CurrentTerms.Split('\n', 2)[0], allocations[line.OrderItemId], line.AcceptedAt.HasValue,
                line.ProofKey.HasValue && (!boarding || custody?.ReturnOfferedAt is { } returnedAt && line.EndsAt <= returnedAt),
                boarding ? posted.Contains(line.OrderItemId) : line.AcceptedAt.HasValue)).ToArray();
        }
        await tx.CommitAsync(ct);
        DateTimeOffset? reviewNotBefore = !boarding && role==OrderAfterSaleRole.Reviewer && dispute is { Decision: null }
            && funds.Prepaid>0 && now.UtcDateTime<order.DueAt ? order.DueAt : null;
        var canReview = role == OrderAfterSaleRole.Reviewer && dispute is { Decision: null }
            && (!boarding || custody?.ReturnConfirmedAt is not null) && reviewNotBefore is null
            && dispute.Evidence.Any(item => item.Party == "buyer") && dispute.Evidence.Any(item => item.Party == "merchant");
        return new(key, order.Category, funds.OrderNumber, funds.Paid, dispute is null or { State: "closed" } ? 0 : funds.Prepaid,
            dispute?.Id, dispute?.Reason, dispute?.Decision, dispute?.ApprovedRefund, funds.RefundKey, funds.AppliedAt,
            dispute?.State == "closed", role == OrderAfterSaleRole.Buyer && dispute is null && funds.Paid > 0 && order.State == "Open",
            canReview, role == OrderAfterSaleRole.Reviewer && funds.AppliedAt.HasValue && dispute?.State == "awaiting-refund",
            boarding && funds.BoardingPhotoRequired, dispute?.Evidence.Select(item => new AfterSaleEvidence(item.Party, item.Statement,
                item.CreatedOnUtc, item.PhotoTransferKey)).ToArray() ?? [], photos.ToArray(), lines, reviewNotBefore);
    }

    private static async Task RequireBoardingReviewPhotosAsync(NpgsqlConnection db, NpgsqlTransaction tx, OccasionOrderCore order,
        Guid actor, Guid[]? checkedTransfers, CancellationToken ct)
    {
        var custody = await ReadBoardingCustodyCoreAsync(db, tx, order.Id, ct);
        if (custody.ReturnConfirmedBy == actor)
            throw new ShopRegistrationException("归还签收人不能复核本单。",403);
        var required = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT BoardingPhotoRequired FROM dbo.OccasionQuote WHERE QuoteKey=@QuoteKey
            """,new { order.QuoteKey },tx,cancellationToken:ct));
        if (required && (custody is not { HasIntakePhoto: true, HasReturnPhoto: true, IntakeKey: { } intake, ReturnKey: { } returned }
            || checkedTransfers is not { Length: 2 } || !checkedTransfers.Contains(intake) || !checkedTransfers.Contains(returned)))
            throw OccasionConflict("请先核对本单接管及归还照片，再提交裁定。");
    }

    private sealed record AfterSaleFunds(string OrderNumber, decimal Paid, decimal Prepaid, Guid? RefundKey, DateTime? AppliedAt, bool BoardingPhotoRequired);
}
