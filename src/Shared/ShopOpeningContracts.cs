namespace eShop.Shop.API;

public sealed record ShopOpeningOrderDto(long ShopOrderId, string OrderNumber, decimal PayableAmount,
    string? Decision, string? Reason, DateTime CreatedOnUtc);
public sealed record ShopOpeningOrderPage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopOpeningOrderDto> Data);
public sealed record ShopOpeningOrderReviewRequest(string Decision, string Reason);
public sealed record ShopOpeningRequest([property: System.Text.Json.Serialization.JsonRequired] bool DryRun, string? WarehouseCode = null, long? DraftRevision = null);
public sealed record ShopOpeningDraftLine(long ProductId, string Name, decimal SuggestedQuantity, decimal? SuggestedCost,
    decimal? Quantity, decimal? UnitCost, bool Confirmed = false);
public sealed record ShopOpeningDraft(long Revision, DateOnly OpeningDate, string WarehouseCode,
    IReadOnlyList<ShopOpeningDraftLine> Lines, DateTimeOffset? SavedAtUtc = null, ShopOpeningFinance? Finance = null);
public sealed record ShopOpeningResult(bool DryRun, int ProductCount, int OrderCount, int ReserveOrderCount,
    int IgnoredOrderCount, int UnreviewedOrderCount, int ReservationCount, decimal TotalQuantity,
    decimal TotalCost, int MissingCostCount, IReadOnlyList<ShopOpeningLine> Preview, ShopOpeningFinanceSummary? Finance = null);
public sealed record ShopOpeningFundLine(long AccountId, string Name, int Kind, decimal CurrentBalance,
    decimal? Amount = null, bool Confirmed = false);
public sealed record ShopOpeningMoneyLine(Guid LineKey, string Kind, string Party, string Reference,
    decimal? Amount, DateOnly? DueDate = null, string? Note = null, bool Confirmed = false);
public sealed record ShopOpeningExistingItem(string Kind, string Reference, string Party, decimal Amount);
public sealed record ShopOpeningFinance(IReadOnlyList<ShopOpeningFundLine> Funds,
    IReadOnlyList<ShopOpeningMoneyLine> Balances, IReadOnlyList<ShopOpeningMoneyLine> OtherItems,
    IReadOnlyList<ShopOpeningExistingItem> ExistingItems, string Fingerprint,
    bool OrdersConfirmed = false, bool FundsConfirmed = false, bool NoFunds = false,
    bool BalancesConfirmed = false, bool NoBalances = false, bool OtherConfirmed = false, bool NoOther = false,
    decimal? Equity = null, bool EquityConfirmed = false);
public sealed record ShopOpeningFinanceSummary(decimal Funds, decimal Receivables, decimal Payables,
    decimal AdvancesPaid, decimal AdvancesReceived, decimal OtherAssets, decimal OtherLiabilities,
    decimal HistoricalExpenses, decimal ExpectedEquity, decimal? Equity, decimal Difference);
public sealed record ShopOpeningFinancialRecord(DateOnly? OpeningDate, ShopOpeningFinance? Detail,
    ShopOpeningFinanceSummary? Summary);
public sealed record ShopOpeningLine(long ProductId, string Name, decimal StockQuantity, decimal OpenDemand,
    decimal QuantityOnHand, decimal QuantityReserved, decimal UnitCost, decimal Amount);
public sealed record ShopInventoryReconciliation(DateTime CheckedAtUtc, int MismatchCount, int MissingCostCount,
    IReadOnlyList<ShopInventoryMismatch> Mismatches);
public sealed record ShopInventoryMismatch(long ProductId, string Name, decimal StockQuantity, decimal BalanceAvailable);
