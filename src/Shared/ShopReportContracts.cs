namespace eShop.Shop.API;

public sealed record ShopLedgerEntry(long VoucherId, Guid VoucherKey, string VoucherNumber, string VoucherDate, string SourceType,
    Guid SourceId, int LineNo, long AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit,
    decimal Balance, long? SupplierId, long? CustomerId, long? ProductId, long? WarehouseId, string? AuxiliaryKey, string? Summary);
public sealed record ShopLedgerPage(string From, string To, decimal Opening, decimal Debit, decimal Credit, decimal Closing,
    int PageIndex, int PageSize, long Total, ShopLedgerEntry[] Items);
public sealed record ShopTrialBalanceRow(long AccountId, string AccountCode, string Name, int Category, int Direction,
    decimal OpeningDebit, decimal OpeningCredit, decimal Debit, decimal Credit, decimal ClosingDebit, decimal ClosingCredit);
public sealed record ShopTrialBalance(string Period, bool IsBalanced, decimal OpeningDebit, decimal OpeningCredit, decimal Debit,
    decimal Credit, decimal ClosingDebit, decimal ClosingCredit, int PageIndex, int PageSize, int Total, ShopTrialBalanceRow[] Items);
public sealed record ShopStatementRow(long AccountId, string AccountCode, string Name, int Category, decimal Amount);
public sealed record ShopIncomeStatement(string Period, decimal Revenue, decimal Cost, decimal Expenses, decimal NetIncome,
    int PageIndex, int PageSize, int Total, ShopStatementRow[] Items);
public sealed record ShopBalanceSheet(string Period, decimal Assets, decimal Liabilities, decimal EquityBeforeProfit,
    decimal AccumulatedProfit, decimal Equity, bool IsBalanced, int PageIndex, int PageSize, int Total, ShopStatementRow[] Items);
public sealed record ShopCashFlowRow(string Category, string SourceType, decimal Inflows, decimal Outflows);
public sealed record ShopSalesChannelRow(string Channel, decimal Revenue, decimal? Cost, decimal? GrossProfit,
    decimal VoucherDebit, decimal VoucherCredit, decimal Inflows, decimal Outflows);
public sealed record ShopCashFlowStatement(string Period, decimal Opening, decimal Inflows, decimal Outflows, decimal NetFlow, decimal Closing,
    decimal OperatingNet, decimal InvestingNet, decimal FinancingNet, decimal UnclassifiedNet, int PageIndex, int PageSize, int Total, ShopCashFlowRow[] Items);
public sealed record ShopPeriodCloseCheck(string Code, bool Passed, long Count);
public sealed record ShopPeriodCloseStatus(ShopAccountingPeriod Period, bool CanClose, ShopPeriodCloseCheck[] Checks,
    ShopOpenItemAging PayableAging, ShopOpenItemAging ReceivableAging);
public sealed record ShopPeriodReopenRequest(string Reason);
