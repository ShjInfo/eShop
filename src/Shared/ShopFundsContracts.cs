namespace eShop.Shop.API;

public sealed record ShopFinanceRole(string Role);

public sealed record ShopFundAccount(long Id, Guid AccountKey, string Name, int Kind, string? BankName,
    string? AccountNoLastFour, string CurrencyCode, bool IsDefault, bool IsActive, long RowVersion);

public sealed record ShopFundAccountCreate(Guid AccountKey, string Name, int Kind, string? BankName,
    string? AccountNo, bool IsDefault);

public sealed record ShopFundAccountUpdate(long Id, long RowVersion, string Name, int Kind, string? BankName,
    string? AccountNo, bool IsDefault);

public sealed record ShopFundAccountToggle(long RowVersion, bool IsActive);

public sealed record ShopFundPost(Guid TransactionKey, long AccountId, decimal Amount,
    string? SourceType = null, Guid? SourceId = null, DateTimeOffset? OccurredOnUtc = null, string? Remark = null);

public sealed record ShopFundReverse(Guid TransactionKey, DateTimeOffset? OccurredOnUtc = null, string? Remark = null);

public sealed record ShopFundTransaction(long Id, Guid TransactionKey, long AccountId, int Direction, decimal Amount,
    long? CounterAccountId, string SourceType, Guid SourceId, DateTime OccurredOnUtc, string? Remark,
    Guid CreatedBy, DateTime CreatedOnUtc, decimal BalanceAfter, bool Overdrawn, long? ReversesTransactionId);

public sealed record ShopFundTransactionPage(int PageIndex, int PageSize, long Total,
    IReadOnlyList<ShopFundTransaction> Items);

public sealed record ShopFundBalance(ShopFundAccount Account, decimal Opening, decimal Receipts,
    decimal Payments, decimal Closing);
