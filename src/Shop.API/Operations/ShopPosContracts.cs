using System.Text.Json.Serialization;

namespace eShop.Shop.API;

internal sealed record PosQr(long Id, Guid QrKey, string Name, string Provider, string MerchantName, string AccountMask,
    long FundAccountId, bool IsDefault, bool IsActive, long RowVersion, DateTime UpdatedOnUtc);
internal sealed record PosQrWrite(Guid QrKey, string Name, string Provider, string MerchantName, string AccountMask,
    long FundAccountId, byte[]? Image, string? Mime, bool IsDefault, bool IsActive = true, long RowVersion = 0);
internal sealed record PosQrState(long RowVersion, bool Value);

internal sealed record PosTerminalInput(Guid TerminalKey, string Name, long WarehouseId, decimal TaxRate = 0);
internal sealed record PosPickupInput(string? Code, long TerminalId);
internal sealed record PosPickupResult(string OrderNumber, string ElectronicToken);
internal sealed record PosPickupLine(string ProductName,decimal Quantity,decimal Amount);
internal sealed record PosPickupPreview(string OrderNumber,string ShopName,string CurrencyCode,decimal Amount,PosPickupLine[] Lines);
internal sealed record PosTerminal(long Id, Guid TerminalKey, string Name, string Mode, long WarehouseId, decimal TaxRate)
{
    [JsonIgnore]
    public string DisplayName => $"{Name} · #{Id}";
}
internal sealed record PosOpenShift(Guid ShiftKey, long TerminalId, decimal OpeningCash);
internal sealed record PosCloseShift(decimal? CountedCash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CountedQr = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CountedCard = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedRevision = null);
internal sealed record PosShiftHandover(Guid NextShiftKey, PosCloseShift Close, decimal? OpeningCash, string? OpeningReason, Guid? NextCashier = null);
internal sealed record PosShiftHandoverResult(PosShiftCloseSnapshot Closed, PosShift Opened)
{
    public string[]? LossWarnings { get; init; }
}
internal sealed record PosShiftCloseSnapshot(long ShiftId, long TerminalId, DateOnly BusinessDay, DateTime ClosedOnUtc,
    decimal OpeningCash, PosDrawerAmount Cash, PosDrawerAmount Qr, PosDrawerAmount Card, string? Reason);
internal sealed record PosDrawerAmount(decimal Expected, decimal Counted)
{
    public decimal Difference => Counted - Expected;
}
internal sealed record PosDayCut(TimeOnly Cutover, DateOnly BusinessDay);
internal sealed record PosDayCutChange(TimeOnly Cutover);
internal sealed record PosDayTender(string Method, long Orders, decimal Sales, long Returns, decimal Refunds, decimal Difference)
{
    public decimal Net => Sales - Refunds;
}
internal sealed record PosDaySnapshot(DateOnly BusinessDay, long Shifts, long LegacyShifts, DateTime ClosedOnUtc, PosDayTender[] Tenders);
internal sealed record PosQrReconcile(decimal? CountedQr, string? Note);
internal sealed record PosShift(long Id, Guid ShiftKey, long TerminalId, Guid OpenedBy, decimal OpeningCash,
    DateTime? ClosedOnUtc, decimal? CountedCash, decimal? ExpectedCash)
{
    public string[]? LossWarnings { get; init; }
}
internal sealed record PosSaleLine(long ProductId, decimal Quantity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OverridePrice = null);
internal sealed record PosStaffPermissionChange(string[] Permissions);
internal sealed record PosStaffPermissionRow(Guid UserId, string? DisplayName, string Role, string[] Permissions);
internal sealed record PosSaleScope(int ShopId, Guid Cashier);
internal sealed record PosTenderInput(string Provider, string Method, decimal Received, long? FundAccountId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? QrId = null);
internal sealed record PosSaleInput(Guid SaleKey, long ShiftId, PosSaleLine[] Lines, PosTenderInput Tender,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MemberCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CouponCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ExpectedAmount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long RedeemPoints = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PosSaleScope? Scope = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomerPhone { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TerminalId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TerminalKey { get; init; }
}
internal sealed record PosRefundInput(long ShiftId, ShopSalesReturnRequestLine[] Lines, string? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null);
internal sealed record PosReceiptLine(long DeliveryItemId, string ProductName, decimal Quantity, decimal UnitPrice, decimal Amount,
    decimal Discount = 0);
internal sealed record PosReceipt(long OrderId, Guid SaleKey, string ReceiptNumber, string ShopName, string Terminal,
    Guid Cashier, DateTime CreatedOnUtc, decimal Amount, decimal Tax, Guid PaymentKey, string Provider, string Method,
    decimal Received, decimal ChangeDue, decimal RefundedAmount, string PaymentStatus, PosReceiptLine[] Lines,
    decimal Discount = 0, string? MemberCode = null, long PointsEarned = 0, long PointsBalance = 0, string? CouponCode = null,
    long PointsRedeemed = 0, string? Reference = null, bool ReferenceRepeated = false)
{
    public int ShopId { get; init; }
    public long ShiftId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClaimCode { get; init; }
    public string? ElectronicToken { get; init; }
    public string? ShopAddress { get; init; }
    public string[]? LossWarnings { get; init; }
}
internal sealed record PosRefundResult(ShopSalesReturn Return, decimal Amount, decimal RefundedAmount, string PaymentStatus)
{
    public string[]? LossWarnings { get; init; }
}
internal sealed record PosProduct(long Id, string? Barcode, string? Sku, string Name, decimal Price,
    bool? TrackInventory = null, decimal? Available = null, decimal ReorderPoint = 0,string? Category = null);
internal sealed record PosLowStock(long ProductId, string Name, decimal Available, decimal ReorderPoint);
internal sealed record PosReorderPoint(decimal? Quantity);
internal sealed record PosMemberInput(string Code);
internal sealed record PosMember(string Code, long Balance);
internal sealed record PosPlatformMemberLookup(string Code);
internal sealed record PosCouponInput(string Code, decimal Discount, DateTimeOffset ExpiresOnUtc);
internal sealed record PosCouponQuote(string Code, string? MemberCode, PosSaleLine[] Lines);
internal sealed record PosCouponCampaign(string Code, string Name, bool IsPercentage, decimal Discount, int? AllowedShopId,
    long[] ProductIds, int[] CategoryIds, decimal MinimumAmount, int MinimumUnits, int ClaimLimit,
    DateTimeOffset StartsOnUtc, DateTimeOffset ExpiresOnUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TotalLimit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Stackable { get; init; }
}
internal sealed record PosCouponInfo(string Code, decimal Discount, DateTime ExpiresOnUtc);
internal sealed record PosActiveShift(PosShift? Shift, long? LastShiftId = null);
internal sealed record PosShiftSummary(long Id, DateTime? ClosedOnUtc, decimal OpeningCash, decimal? CountedCash,
    decimal ExpectedCash, decimal CashSales, decimal CashRefunds, decimal CardSales, decimal CardRefunds, decimal QrSales, decimal QrRefunds,
    decimal ManualQrSales, decimal ManualQrRefunds, decimal ExpectedQr, decimal? CountedQr, decimal? QrDifference, string? QrNote,
    string? Revision = null)
{
    public PosShiftCloseSnapshot? CloseSnapshot { get; init; }
}

public sealed record PosMemberIdentity(string MemberCode, long Balance = 0);
public sealed record PlatformMemberNotice(int ShopId,Guid CheckoutKey,DateTimeOffset ExpiresOnUtc);
public sealed record PlatformMemberState(string Code,DateTimeOffset ExpiresOnUtc,PlatformMemberNotice[] Checkouts);
public sealed record ShopMemberConsumptionPlan(int ShopId,bool Enabled,string Name,string ConsumptionTerms,long Version);
internal sealed record ShopMemberConsumptionPlanWrite(bool Enabled,string Name,string ConsumptionTerms,long ExpectedVersion);
public sealed record CustomerConsumptionItem(string Name,decimal Quantity,decimal UnitPrice,decimal Amount);
public sealed record CustomerConsumptionOrder(long Id,string Number,DateTime CreatedOnUtc,string CurrencyCode,decimal Amount,string Status,string Channel,bool IsSimulated=false)
{
    public CustomerConsumptionItem[] Items {get;init;}=[];
    public bool HasReturns {get;init;}
}
public sealed record CustomerConsumptionPage(int ShopId,string ShopName,int PageIndex,int PageSize,long Total,CustomerConsumptionOrder[] Orders);
public sealed record PlatformConsumptionEntry(DateOnly Date, bool Refund, string Currency, decimal Amount, string Shop, string OrderNumber);
public sealed record PlatformConsumptionMonth(bool Available, PlatformConsumptionEntry[] Entries, bool Incomplete = false);
internal sealed record PosCustomerCheckoutInput(Guid CheckoutKey,long ShiftId,string MemberCode,PosSaleLine[] Lines,
    decimal ExpectedAmount,string? CouponCode=null,long RedeemPoints=0,PosSaleScope? Scope=null);
public sealed record PosCheckoutDecision(bool Confirm);
public sealed record PosCheckoutPaymentReport(string Method,decimal Amount,string? Reference=null);
internal sealed record PosCheckoutReceiptReview(string Result,string Note);
internal sealed record PosCheckoutCompletion(bool Simulated=false,long? QrId=null,long? FundAccountId=null,string? Reference=null);
public sealed record PosCheckoutItem(long ProductId,string Name,decimal Quantity,decimal UnitPrice,decimal Amount);
public sealed record PosCustomerCheckout(Guid CheckoutKey,int ShopId,string ShopName,string State,DateTime CreatedOnUtc,
    DateTime ExpiresOnUtc,decimal Subtotal,decimal Discount,decimal Amount,PosCheckoutItem[] Items)
{
    public string Currency=>"CNY";
    public bool PaymentAvailable=>false;
    public string PaymentHint=>"本店尚未开通在线支付，确认清单不会扣款；请与收银员核对付款安排。";
    public string? ReportedMethod {get;init;}
    public string? ReportedReference {get;init;}
    public string? ReceiptReview {get;init;}
    public string? ReceiptReviewNote {get;init;}
    public string[] PaymentMethods {get;init;}=[];
    public long? CompletedOrderId {get;init;}
    public string? ReceiptNumber {get;init;}
    public bool IsSimulated {get;init;}
}
public sealed record PosOrderClaim(Guid Code);
public sealed record PosCustomerReview(string Comment, int? Rating);
public sealed record PosCustomerOrderRow(int ShopId, Guid SaleKey, string ShopName, string ReceiptNumber,
    DateTime CreatedOnUtc, decimal Amount, decimal RefundedAmount, string PaymentStatus, string Method)
{
    public string Channel => "POS";
}
public sealed record PosCustomerOrderItem(long? ProductId, string ProductName, decimal Quantity, decimal UnitPrice, decimal Amount);
public sealed record PosCustomerOrderDetail(PosCustomerOrderRow Order, Guid Cashier, long ShiftId, PosCustomerOrderItem[] Items);
public sealed record PosCustomerOrderPage(PosCustomerOrderRow[] Orders, int UnavailableShops, bool HasNext);

internal static class PosPointPolicy
{
    internal const int PointsPerYuan = 100;
    internal static decimal Discount(long points) => (decimal)points / PointsPerYuan;
}

internal sealed record PosLossLimit(decimal Threshold, string Action)
{
    [JsonIgnore]
    internal bool AllowsOffline => Action == "Warn";
}
internal sealed record PosLossRules(PosLossLimit? DuplicateScan, PosLossLimit? Discount, PosLossLimit? RefundAmount,
    PosLossLimit? RefundCount, PosLossLimit? CloseDifference);
internal sealed record PosLossDecision(bool Approve, string? Reason);
internal sealed record PosLossScan(Guid ScanId, long ProductId, decimal ElapsedSeconds, bool Offline = false);
internal sealed record PosLossLogRow(Guid Id, string Type, Guid Cashier, string Action, decimal Value, decimal Threshold,
    string Detail, DateTime CreatedOnUtc, DateTime? ExpiresOnUtc, string Status, Guid? DecidedBy,
    DateTime? DecidedOnUtc, string? Reason);
