namespace eShop.Shop.API;

public sealed record ShopOpeningScanIssue(string Code,string Severity,string Title,string Description,int Step,string Action);
public sealed record ShopOpeningFundBridge(long AccountId,string Name,bool Active,decimal RecordedBefore,
    decimal IncomeAfter,decimal ExpenseAfter,decimal CurrentBalance,int BeforeCount,int AfterCount);
public sealed record ShopOpeningVoucherFinding(Guid VoucherKey,DateOnly Date,string Number,string Memo,
    string AccountCode,string AccountName,decimal Debit,decimal Credit,bool NeedsNatureCheck);
public sealed record ShopOpeningScan(DateTime ScannedAtUtc,DateOnly OpeningDate,long DraftRevision,string Path,
    bool BlocksActivation,int ProductCount,int OpenOrderCount,int BeforeVoucherCount,int AfterVoucherCount,
    ShopOpeningScanIssue[] Issues,ShopOpeningFundBridge[] Funds,ShopOpeningVoucherFinding[] Vouchers);
