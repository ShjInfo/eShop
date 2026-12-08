namespace eShop.Shop.API;

public sealed record ShopRefundConfirmation(Guid RefundKey, Guid ShopKey, Guid PlatformShopOrderKey,
    Guid? ReturnKey, decimal Amount, decimal PaidAmount, string CurrencyCode, string Status,
    DateTimeOffset PaidOnUtc, DateTimeOffset OccurredOnUtc)
{
    public bool IsValid() => RefundKey != Guid.Empty && ShopKey != Guid.Empty && PlatformShopOrderKey != Guid.Empty
        && ReturnKey != Guid.Empty && CurrencyCode == "CNY" && Status == "Succeeded"
        && Money(Amount) && Money(PaidAmount) && Amount <= PaidAmount
        && PaidOnUtc > DateTimeOffset.UnixEpoch && OccurredOnUtc >= PaidOnUtc
        && OccurredOnUtc <= DateTimeOffset.UtcNow.AddMinutes(5);

    private static bool Money(decimal value) =>
        value > 0 && value < 100_000_000_000_000m && decimal.Round(value, 4) == value;
}

public sealed record ShopRefundResult(Guid RefundKey, long OrderId, long? SalesReturnId, decimal Amount,
    decimal ReceivableAmount, decimal PrepaidAmount, long FundTransactionId, DateTime OccurredOnUtc);

public sealed record ShopRefundAccount(long OrderId, decimal PaidAmount, decimal RefundedAmount,
    decimal PrepaidAmount, decimal ReceivableAmount, decimal ReceivableRefunded, decimal ReceivableSettled,
    IReadOnlyList<ShopRefundResult> Refunds);

