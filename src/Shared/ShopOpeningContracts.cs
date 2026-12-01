namespace eShop.Shop.API;

public sealed record ShopOpeningOrderDto(long ShopOrderId, string OrderNumber, decimal PayableAmount,
    string? Decision, string? Reason, DateTime CreatedOnUtc);
public sealed record ShopOpeningOrderPage(int PageIndex, int PageSize, long Count, IReadOnlyList<ShopOpeningOrderDto> Data);
public sealed record ShopOpeningOrderReviewRequest(string Decision, string Reason);
public sealed record ShopOpeningRequest([property: System.Text.Json.Serialization.JsonRequired] bool DryRun, string? WarehouseCode = null, long? DraftRevision = null);
public sealed record ShopOpeningDraftLine(long ProductId, string Name, decimal SuggestedQuantity, decimal? SuggestedCost,
    decimal? Quantity, decimal? UnitCost, bool Confirmed = false);
public sealed record ShopOpeningDraft(long Revision, DateOnly OpeningDate, string WarehouseCode,
    IReadOnlyList<ShopOpeningDraftLine> Lines, DateTimeOffset? SavedAtUtc = null, ShopOpeningFinance? Finance = null,
    ShopOpeningBridgeConfirmation? Bridge = null);
public sealed record ShopOpeningResult(bool DryRun, int ProductCount, int OrderCount, int ReserveOrderCount,
    int IgnoredOrderCount, int UnreviewedOrderCount, int ReservationCount, decimal TotalQuantity,
    decimal TotalCost, int MissingCostCount, IReadOnlyList<ShopOpeningLine> Preview, ShopOpeningFinanceSummary? Finance = null);
public sealed record ShopOpeningFundLine(long AccountId, string Name, int Kind, decimal CurrentBalance,
    decimal? Amount = null, bool Confirmed = false);
public sealed record ShopOpeningMoneyLine(Guid LineKey, string Kind, string Party, string Reference,
    decimal? Amount, DateOnly? DueDate = null, string? Note = null, bool Confirmed = false,
    string? AuxiliaryCode = null, IReadOnlyList<ShopOpeningDocumentPhoto>? Photos = null);
public sealed record ShopOpeningDocumentPhoto(Guid Id, string FileName, string ContentType, byte[] Data);

// Optional business classifications, not replacements for a shop's chart of accounts.
public sealed record ShopOpeningAuxiliary(string Code, string Category, string Name, string Kind, string AccountCode);
public static class ShopOpeningAuxiliaries
{
    public static IReadOnlyList<ShopOpeningAuxiliary> All { get; } = Array.AsReadOnly(new ShopOpeningAuxiliary[] {
        new("WL-YS-01","应收账款","客户货款","Receivable","1122"),
        new("WL-YS-02","应收账款","客户服务欠款","Receivable","1122"),
        new("WL-YF-01","应付账款","供应商货款","Payable","220202"),
        new("WL-YF-02","应付账款","采购尾款","Payable","220202"),
        new("WL-YU-01","预付账款","采购预付款","AdvancePaid","1123"),
        new("WL-YU-02","预付账款","采购订金","AdvancePaid","1123"),
        new("WL-YUS-01","预收账款","客户预付货款","AdvanceReceived","2203"),
        new("WL-YUS-02","预收账款","销售订金","AdvanceReceived","2203"),
        new("QT-YJ-01","已付押金","房租押金","DepositPaid","1221"),
        new("QT-YJ-02","已付押金","设备保证金","DepositPaid","1221"),
        new("QT-YJ-03","已付押金","物流押金","DepositPaid","1221"),
        new("QT-SY-01","已收押金","包装物押金","DepositReceived","2241"),
        new("QT-SY-02","已收押金","租赁保证金","DepositReceived","2241"),
        new("QT-QF-01","尚未支付费用","房租欠费","AccruedExpense","2241"),
        new("QT-QF-02","尚未支付费用","水电欠费","AccruedExpense","2241"),
        new("QT-QF-03","尚未支付费用","物业欠费","AccruedExpense","2241"),
        new("QT-YF-01","预付费用","预付租金","PrepaidExpense","1123"),
        new("QT-YF-02","预付费用","预付保险费","PrepaidExpense","1123"),
        new("QT-YF-03","预付费用","预付服务费","PrepaidExpense","1123"),
        new("QT-LS-01","已结清历史费用","已结清租金","SettledExpense",""),
        new("QT-LS-02","已结清历史费用","已结清水电费","SettledExpense",""),
        new("QT-LS-03","已结清历史费用","其他已结清费用","SettledExpense","")
    });
    public static ShopOpeningAuxiliary? Find(string? code) => All.FirstOrDefault(x=>x.Code==code);
    public static bool IsBalance(string kind) => kind is "Receivable" or "Payable" or "AdvancePaid" or "AdvanceReceived";
    public static string[] MatchParties(IEnumerable<string> source,string? query) => source
        .Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(x=>x.Contains(query?.Trim()??"",StringComparison.OrdinalIgnoreCase))
        .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
    public const int MaxPhotoBytes=2*1024*1024;
    public const int MaxDraftPhotoBytes=8*1024*1024;
}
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

public sealed record ShopOpeningBridgeFundInput(long AccountId,decimal? CutoffActual,decimal? CurrentActual);
public sealed record ShopOpeningBridgeInput(string BusinessFingerprint,string DraftFingerprint,
    ShopOpeningBridgeFundInput[] Funds,decimal? OpeningEquity,bool CutoffFactsConfirmed=false,
    bool SourceBusinessConfirmed=false,string Evidence="");
public sealed record ShopOpeningBridgeRequest(long DraftRevision,ShopOpeningBridgeInput Input);
public sealed record ShopOpeningBridgeConfirmation(ShopOpeningBridgeInput Input,Guid ConfirmedBy,DateTimeOffset ConfirmedAtUtc,Guid ConfirmationKey=default);
public sealed record ShopOpeningBridgeFund(long AccountId,string Name,int Kind,bool Active,decimal RecordedBefore,
    decimal IncomeAfter,decimal ExpenseAfter,decimal RecordedCurrent,decimal? CutoffActual,decimal? CurrentActual,
    decimal? ExpectedCurrent,decimal? Difference,decimal? OpeningAdjustment);
public sealed record ShopOpeningBridgeVoucher(Guid VoucherKey,string Number,DateOnly Date,string Source,
    decimal Amount,bool NatureNeedsCheck,bool HasPostedCorrection,int DocumentCount);
public sealed record ShopOpeningBridgeReport(DateOnly OpeningDate,long DraftRevision,string BusinessFingerprint,string DraftFingerprint,
    bool Eligible,bool Confirmed,string[] Blockers,string[] Checks,ShopOpeningBridgeFund[] Funds,ShopOpeningBridgeVoucher[] Vouchers,
    int FundTransactionCount,int PostedVoucherCount,decimal StockCost,decimal NonFundNetAssets,
    decimal ExpectedOpeningEquity,decimal? ConfirmedOpeningEquity,decimal? EquityDifference,
    decimal SubsequentFundNet,decimal DraftEquity,bool PlatformAuditAvailable,ShopOpeningBridgeConfirmation? Confirmation=null);
