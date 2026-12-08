namespace eShop.PlatformBilling;

public sealed record PlatformLedgerOption(string Key, string Label);
public sealed record PlatformLedgerBalance(string Code, string Name, decimal Opening, decimal Debit, decimal Credit,
    decimal YearDebit, decimal YearCredit)
{
    public decimal Closing => Opening + Debit - Credit;
}

public sealed record PlatformLedgerCenter(string Key, string Name, decimal OpeningDebit, decimal OpeningCredit,
    decimal Debit, decimal Credit, decimal ClosingDebit, decimal ClosingCredit);
public sealed record PlatformLedgerEntry(DateOnly Date, string Voucher, string Center, decimal Debit, decimal Credit, decimal Balance);
public sealed record PlatformAuxiliaryBalance(string Auxiliary, decimal Opening, decimal Debit, decimal Credit)
{
    public decimal Closing => Opening + Debit - Credit;
}
public sealed record PlatformLedgerPage(string Month, PlatformLedgerOption[] Accounts, PlatformLedgerOption[] Centers,
    PlatformLedgerBalance[] Balances, PlatformLedgerCenter[] CenterTotals, PlatformLedgerCenter ConsolidatedCenters, PlatformLedgerCenter Platform,
    int DifferenceCount, PlatformLedgerEntry[] Entries, bool HasMore, PlatformAuxiliaryBalance[] Auxiliary, bool AuxiliaryReconciled);
public sealed record PlatformLedgerVoucherLine(string Code, string Name, decimal Debit, decimal Credit, string? Bank, string? Auxiliary);
public sealed record PlatformLedgerVoucher(string Number, DateOnly Date, string Center, string Reference, string Description,
    string SourceMonth, string? Related, PlatformLedgerVoucherLine[] Lines);
public sealed record PlatformPeriodAdjustmentInput(Guid Id, string Kind, string Center, DateOnly PostingDate,
    string Auxiliary, string Reference, string Note, decimal Amount);
public sealed record PlatformLedgerPeriodInput(string Month, string Action, int Version, string Reason);
public sealed record PlatformLedgerArchive(int Version, Guid Actor, DateTime RecordedAt, decimal NetProfit, Guid[] Vouchers, string Digest);
public sealed record PlatformLedgerPeriodEvent(int Version, string Action, Guid Actor, string Reason, Guid[] Vouchers, DateTime RecordedAt);
public sealed record PlatformLedgerPeriod(string Month, bool Closed, int Version, DateOnly? Opening, int Drafts,
    DateOnly? PendingPrior, bool LaterClosed, decimal PendingProfit, PlatformLedgerArchive[] Archives, PlatformLedgerPeriodEvent[] Events);
public sealed record PlatformStatementRow(string Label, decimal? Amount, decimal? Previous, decimal? PriorYear, decimal? YearToDate,
    string? Date = null, string? Voucher = null, string? Center = null, string? Auxiliary = null);
public sealed record PlatformStatementTable(string Key, string Title, PlatformStatementRow[] Rows);
public sealed record PlatformStatements(string Month, string Range, string Revision, PlatformStatementTable[] Tables, string[] Notes);
public sealed record PlatformCycleLine(string Kind, int ShopId, string Shop, string Scope, DateOnly Date,
    DateOnly PostingDate, string Voucher, string Reference, string Action, decimal Due, decimal Adjustment, decimal Paid);
public sealed record PlatformCycleBalance(string Kind, int ShopId, string Shop, string Scope, decimal Opening,
    decimal Due, decimal Adjustment, decimal Paid, decimal Closing, decimal Ledger)
{
    public decimal Difference => Closing - Ledger;
}
public sealed record PlatformCycleGoods(long Campaign, int ShopId, string Shop, DateOnly Settled,
    decimal Gross, decimal Loss, decimal Paid, decimal Outstanding, decimal Fee);
public sealed record PlatformCycleGoodsPayment(long Campaign, int ShopId, string Reference, decimal Amount);
public sealed record PlatformCycleReport(DateOnly Start, DateOnly End, string Version, PlatformCycleBalance[] Balances,
    PlatformCycleLine[] Lines, PlatformCycleGoods[] Goods, PlatformCycleGoodsPayment[] GoodsPayments);

public sealed record PlatformInvestorRow(string Section, string Label, decimal? Current,
    decimal? Previous = null, decimal? PriorYear = null, decimal? YearToDate = null);
public sealed record PlatformInvestorPackage(string Month, string Version, int ArchiveVersion, PlatformInvestorRow[] Rows, string[] Notes, string Scope = "month", PlatformInvestorDisclosure? Disclosure = null, string? ScopeArchives = null);
public sealed record PlatformInvestorApproval(string Version, bool Confirmed);
public sealed record PlatformInvestorRelease(string Version, DateTimeOffset ReleasedAt);
public sealed record PlatformInvestorDisclosure(string Audit, string Matter, string Frequency, decimal? ProfitImpact, decimal? CashImpact);
