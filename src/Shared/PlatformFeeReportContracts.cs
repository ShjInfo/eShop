namespace eShop.PlatformBilling;

public sealed record PlatformFeeReport(string Month, PlatformFeeSummary Total, PlatformFeeSummary[] Districts);

public sealed record PlatformFeeSummary(Guid DistrictId, string Name, int OpenedShops, int? RegisteredCustomers,
    decimal NetSales, decimal TransactionFee, decimal ToolFee, decimal Estimated, decimal Receivable, decimal Received, decimal Outstanding,
    int MissingSales, int MissingToolStatus, int ChangedBillingBases, PlatformFeeShop[] Shops);

public sealed record PlatformFeeShop(int Id, string Name, decimal? NetSales, decimal? TransactionFee, decimal? ToolFee,
    decimal? Estimated, decimal? Receivable, decimal Received, string? ToolReference, string? BillReference,
    bool BillingBasisChanged, DateOnly? BillDate, long? BillVoucherId)
{
    public decimal? Outstanding => Receivable is { } amount ? Math.Max(0, amount - Received) : null;
    public decimal? RefundAdjustedCharge { get; init; }
    public decimal CustomerCredit => Math.Max(0, Received - (Receivable ?? 0));
}

public sealed record PlatformFeeCommand(string Action, string Reference, bool? ToolBillable, decimal? Amount,
    DateOnly? ReceiptDate = null, long? BankAccountId = null, long? OriginalBillId = null, string? Reason = null);

public sealed record PlatformFeeAccountingSetup(string LegalName, string? BankLabel);
public sealed record PlatformFeeReceipt(string Reference, decimal Amount, DateOnly ReceiptDate, long BankAccountId);
public sealed record PlatformFeeBankAccount(long Id, string Label);
public sealed record PlatformFeeAccountingHeader(string? LegalName, PlatformFeeBankAccount[] BankAccounts)
{
    public PlatformBankAccountStatus[] BankAccountHistory { get; init; } = [];
    public PlatformBankAccountAudit[] RecentBankAccountChanges { get; init; } = [];
}
public sealed record PlatformBankAccountStatus(long Id, string Label, bool Active);
public sealed record PlatformBankAccountAudit(long BankAccountId, string Action, string OldLabel, string NewLabel,
    string Reason, DateTime RecordedAt);
public sealed record PlatformBankAccountChange(string Action, string ExpectedLabel, string? Label, string Reason);
public sealed record PlatformFeeAccountingTotals(decimal Receivable, decimal Received, decimal Outstanding,
    decimal CustomerCredit, decimal LedgerBalance, int Discrepancies, int LegacyReceipts,
    decimal GroupBuyingReceivable, decimal GroupBuyingReceived, decimal GroupBuyingOutstanding);
public sealed record PlatformFeeLedgerAccount(string Code, string Name, decimal Debit, decimal Credit);
public sealed record PlatformFeeVoucher(long Id, int ShopId, string ShopName, string Kind, string Reference,
    DateOnly PostingDate, decimal TransactionFee, decimal ToolFee, decimal CashAmount, string? BankLabel, bool Legacy,
    long? CampaignId, decimal GroupBuyingFee, decimal? GroupBuyingOutstanding);
public sealed record PlatformFeeAccountingReport(string Month, PlatformFeeAccountingHeader Header,
    PlatformFeeAccountingTotals Totals, PlatformFeeLedgerAccount[] Accounts, PlatformFeeVoucher[] Vouchers, bool HasNextPage);

// A corrected bill keeps its original voucher and adds a red reversal plus a new billing round.
public sealed record PlatformFeeReversalRequest(string Reason);
public sealed record PlatformFeeReversal(long Id, long VoucherId, int ShopId, string ShopName, string Reference,
    DateOnly PostingDate, decimal TransactionFee, decimal ToolFee, string Reason, Guid Actor, DateTime RecordedAt);
// Older receipts without a bank account can be allocated to one by the platform owner.
public sealed record PlatformLegacyReceiptAllocation(long BankAccountId, DateOnly ValueDate, string Reason);
public sealed record PlatformLegacyReceipt(long Id, int ShopId, string ShopName, string Reference, DateOnly PostingDate,
    decimal Amount, long? BankAccountId, string? BankLabel, DateOnly? ValueDate, string? Reason, Guid? Actor, DateTime? RecordedAt)
{
    public bool Allocated => BankAccountId.HasValue;
}

// Platform monthly ledger state for the finance verification page.
public sealed record PlatformLedgerMonthStatus(string Month, string State, decimal Revenue, decimal Cost,
    decimal NetIncome, int CoveredShops, int EligibleShops, decimal ServiceFeeRate, string? SourceReference,
    DateTime? PublishedAt, int LineCount);

public sealed record PlatformResponsibilityCenterRow(string Key, string Name, bool Active,
    decimal Receivable, decimal Received, decimal Outstanding, decimal CustomerCredit,
    decimal Income, decimal GroupBuyingIncome, decimal CashIn, decimal Expense, decimal BankOut = 0)
{
    public decimal NetCash => CashIn - BankOut;
    public decimal OperatingResult => Income - Expense;
}

public sealed record PlatformResponsibilityReconciliation(decimal Receivable, decimal Received, decimal Outstanding,
    decimal CustomerCredit, decimal ArBalance, decimal Income, decimal GroupBuyingIncome, decimal CashIn, decimal Expense,
    decimal Debit, decimal Credit, decimal BankOut);
public sealed record PlatformExpenseInput(string CenterKey, DateOnly PostingDate, long BankAccountId,
    string Reference, string Description, decimal Amount);
public sealed record PlatformExpenseRow(long Id, string CenterName, DateOnly PostingDate, string BankLabel,
    string Reference, string Description, decimal Amount);
public sealed record PlatformExpenseBook(decimal Total, PlatformExpenseRow[] RecentExpenses);
public sealed record PlatformDistrictExpenseScope(Guid DistrictId, PlatformFeeBankAccount[] BankAccounts);
public sealed record PlatformDistrictBankInput(string Label);
public sealed record PlatformDistrictPayableInput(Guid Id, DateOnly PostingDate, string Reference,
    string Supplier, string Description, decimal Amount, Guid? OriginalVoucher = null, long? BankAccountId = null);
public sealed record PlatformDistrictPayableRow(Guid Id, string CenterKey, DateOnly PostingDate, string Reference,
    string Description, string Supplier, decimal Amount, Guid? OriginalVoucher);
public sealed record PlatformResponsibilityReport(string Month, PlatformResponsibilityCenterRow[] Centers,
    PlatformResponsibilityReconciliation? Control, PlatformFeeBankAccount[] BankAccounts, PlatformExpenseRow[] RecentExpenses)
{
    public PlatformDistrictExpenseScope[] DistrictExpenseScopes { get; init; } = [];
    public PlatformDistrictPayableRow[] DistrictPayables { get; init; } = [];
    public bool? Balanced => Control is { } ledger
        ? ledger.Receivable == Centers.Sum(c => c.Receivable) && ledger.Received == Centers.Sum(c => c.Received)
            && ledger.Outstanding == Centers.Sum(c => c.Outstanding) && ledger.CustomerCredit == Centers.Sum(c => c.CustomerCredit)
            && ledger.ArBalance == ledger.Outstanding - ledger.CustomerCredit
            && ledger.Income == Centers.Sum(c => c.Income) && ledger.GroupBuyingIncome == Centers.Sum(c => c.GroupBuyingIncome)
            && ledger.CashIn == Centers.Sum(c => c.CashIn) && ledger.Expense == Centers.Sum(c => c.Expense)
            && ledger.Debit == ledger.Credit && ledger.BankOut == Centers.Sum(c => c.BankOut)
        : null;
}

public sealed record PlatformOpeningInput(long Revision, DateOnly OpeningDate, decimal Cash, decimal Bank,
    decimal Receivable, decimal MerchantPayable, decimal OtherAssets, decimal OtherLiabilities, decimal Equity,
    bool Confirm=false);
public sealed record PlatformOpeningRecord(long Revision, DateTime OpeningDate, decimal Cash, decimal Bank,
    decimal Receivable, decimal MerchantPayable, decimal OtherAssets, decimal OtherLiabilities, decimal Equity,
    bool Confirmed, Guid Actor, DateTime RecordedAt);
public sealed record PlatformOpeningStatus(string? LegalName, PlatformOpeningRecord? Record,
    decimal HistoricalFeeReceivable, decimal RegisteredFeeReceipts);
