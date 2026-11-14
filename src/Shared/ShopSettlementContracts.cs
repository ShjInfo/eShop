namespace eShop.Shop.API;

public sealed record ShopSettlementPush(Guid SettlementKey, Guid ShopKey, Guid PlatformOrderGroupKey,
    Guid PlatformShopOrderKey, decimal GrossAmount, decimal PlatformFee, decimal RefundAmount,
    decimal NetAmount, string CurrencyCode, DateOnly PeriodStart, DateOnly PeriodEnd,
    DateTimeOffset PlatformCreatedOnUtc, decimal? PaidAmount = null, DateTimeOffset? SettledOnUtc = null)
{
    public bool IsValid() => SettlementKey != Guid.Empty && ShopKey != Guid.Empty
        && PlatformOrderGroupKey != Guid.Empty && PlatformShopOrderKey != Guid.Empty && CurrencyCode == "CNY"
        && Money(GrossAmount) && Money(PlatformFee) && Money(RefundAmount) && Money(NetAmount)
        && GrossAmount >= 0 && PlatformFee >= 0 && RefundAmount >= 0 && NetAmount == GrossAmount - PlatformFee - RefundAmount
        && PeriodStart > DateOnly.MinValue && PeriodEnd >= PeriodStart
        && PlatformCreatedOnUtc > DateTimeOffset.UnixEpoch && PlatformCreatedOnUtc <= DateTimeOffset.UtcNow.AddMinutes(5)
        && ((PaidAmount is null && SettledOnUtc is null) ||
            (PaidAmount is { } paid && paid >= 0 && Money(paid) && SettledOnUtc is { } settled
                && settled >= PlatformCreatedOnUtc && settled <= DateTimeOffset.UtcNow.AddMinutes(5)));

    private static bool Money(decimal amount) =>
        amount > -100_000_000_000_000m && amount < 100_000_000_000_000m && decimal.Round(amount, 4) == amount;
}

public sealed record ShopSettlementSummary(Guid SettlementKey, long OrderId, Guid PlatformOrderGroupKey,
    Guid PlatformShopOrderKey, decimal GrossAmount, decimal PlatformFee, decimal RefundAmount, decimal ExpectedAmount,
    decimal ActualAmount, decimal DifferenceAmount, int SettlementStatus, string? PeriodStart, string? PeriodEnd,
    DateTime? SettledOnUtc, long? FundTransactionId, int? DifferenceStatus, string? DifferenceType,
    string? Note, Guid? ResolvedBy, DateTime? ResolvedOnUtc);

public sealed record ShopSettlementPage(int PageIndex, int PageSize, long Total, IReadOnlyList<ShopSettlementSummary> Items);

public sealed record ShopSettlementDetail(ShopSettlementSummary Settlement, decimal? ConfirmedOrderPayment,
    decimal PostedOrderRefunds, IReadOnlyList<ShopSettlementCollection> CashCollections);

public sealed record ShopSettlementCollection(Guid CollectionKey, decimal Amount, string CurrencyCode,
    int ReconciliationStatus, DateTime CollectedOnUtc, DateTime? ReconciledOnUtc, Guid? PlatformPaymentKey);

public sealed record ShopSettlementResolution(string DifferenceType, string Note);

public sealed record ShopSettlementCollectionResolution(int ReconciliationStatus, string Note);

