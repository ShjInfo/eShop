namespace eShop.Shop.API;

public sealed record ShopAccountingAccount(long Id, string AccountCode, string Name, int Category,
    int Direction, long? ParentId, int Level, bool IsLeaf, bool IsActive, string? Auxiliary);
public sealed record ShopAccountingAccountNode(ShopAccountingAccount Account, ShopAccountingAccountNode[] Children);
public sealed record ShopAccountingPeriod(long Id, Guid PeriodKey, int Year, int Month, int Status,
    DateTime? ClosedOnUtc, Guid? ClosedBy, long OpeningRevision);
public sealed record ShopAccountMapping(long Id, Guid MappingKey, long? PeriodId, string BusinessEvent,
    string DebitAccountCode, string CreditAccountCode, string? TaxAccountCode, string? Auxiliary,
    bool IsActive, long Revision);
public sealed record ShopAccountMappingUpdate(int Year, int Month, string BusinessEvent,
    string DebitAccountCode, string CreditAccountCode, string? TaxAccountCode, string? Auxiliary,
    bool IsActive, long Revision);
public sealed record ShopAccountingOpeningLine(long AccountId, decimal Debit, decimal Credit,
    string? AuxiliaryKey, string? Note);
public sealed record ShopAccountingOpeningBalances(ShopAccountingPeriod? Period, ShopAccountingOpeningLine[] Lines);
public sealed record ShopAccountingOpeningUpdate(int Year, int Month, long Revision, ShopAccountingOpeningLine[] Lines);

public sealed record ShopOpeningHome(string State, DateOnly? OpeningDate, DateTimeOffset? SavedAtUtc,
    ShopAccountingPeriod? CurrentPeriod, decimal Debit, decimal Credit,
    decimal? Cash, decimal? Bank, decimal? Receivables, decimal? Payables, decimal? Stock, decimal? StockDifference,
    string[] Pending);
