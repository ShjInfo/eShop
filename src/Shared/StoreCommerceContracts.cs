#nullable enable
using System.Text.Json.Serialization;
namespace eShop.StoreCommerce;
public sealed record StorePointsAccount(bool IsMember,long Balance);

public sealed record StoreAttributeInput(string Name, int Kind, string Values);
public sealed record StoreAttributeDefinition(long Id, string Name, int Kind, string Values)
{
    public string KindText => Kind switch { 1 => "数字", 2 => "布尔", _ => "枚举" };
    public string ValuesText => Kind == 2 ? "否；是" : Values;
}

public sealed record StoreReviewInput(string? Comment, int? Rating);
public sealed record StoreReviewReplyInput(string Reply);
public sealed record StoreProductReview(int ProductId, string ProductName, string Comment, int? Rating, DateTime UpdatedOnUtc,
    Guid ReviewId = default, string? Reply = null)
{
    public string RatingText => Rating is { } rating ? $"{rating} / 5 分" : "未评分";
    [JsonIgnore]
    public DateTime UpdatedOnLocal => UpdatedOnUtc.ToLocalTime();
    public bool HasReply => !string.IsNullOrEmpty(Reply);
}
public sealed record StoreReviewPage(StoreProductReview[] Items, bool HasNext)
{
    public int? PageIndex { get; init; }
    public long TotalPages { get; init; }
    public long TotalCount { get; init; }
    public string? ProductName { get; init; }
    public bool AllowsComments { get; init; }
    public bool AllowsRatings { get; init; }
    public StoreReviewInput? OwnReview { get; init; }
}

public sealed record StoreCartChange(int ProductId,int Quantity,long ExpectedRevision)
{
    public long? BundleId { get; init; }
    public Guid[] AttributeValueIds { get; init; } = [];
}
public sealed record StoreCouponChange(string? Code, long ExpectedRevision);
public sealed record StoreCouponClaim(string Code, Guid RequestKey);
public sealed record StoreCouponUse(string OrderNumber, decimal Discount, DateTime UsedOnUtc, DateTime? RestoredOnUtc);
public sealed record StoreCouponGrant(string Code, DateTime ExpiresOnUtc)
{
    public string Name { get; init; } = "活动优惠券";
    public string Status { get; init; } = "";
    public StoreCouponUse[] History { get; init; } = [];
}
public sealed record StoreOwnerTask(StoreTaskInput Task,long Issued,long Used,long Expired);
public sealed record StoreCouponTemplate(string Code,string Name,bool IsPercentage,decimal Discount,decimal MinimumAmount,
    int MinimumUnits,int ClaimLimit,int TotalLimit,string Products,string Categories,DateTimeOffset StartsOnUtc,
    DateTimeOffset ExpiresOnUtc,bool IssuanceEnabled,bool Stackable);
public sealed record StoreOwnerCoupon(StoreCouponTemplate Template,long Issued,long Used,long Expired);
public sealed record StoreTaskInput(string Code,string Name,string Kind,decimal Threshold,string Period,string CouponCode,bool Enabled=true);
public sealed record StoreTaskStatus(string Code,string Name,string Kind,decimal Threshold,string Period,string Reward,decimal Progress,DateTime? CompletedOnUtc,bool SoldOut);
public sealed record StoreTaskStatistics(string Code,string Name,bool Enabled,long Issued,long Used,long Expired)
{
    public decimal RedemptionRate => Issued==0 ? 0 : (decimal)Used/Issued;
}
public sealed record StoreTaskCouponQuote(string Code,long Revision);
public sealed record StoreTaskCoupon(string Code,string TaskName,string CouponName,DateTime ExpiresOnUtc,string Status)
{
    public StoreCouponUse[] History { get; init; } = [];
}
public sealed record StoreBundleComponent(int ProductId, string Name, int Quantity)
{
    [JsonIgnore]
    internal bool TrackInventory { get; init; } = true;
}
public sealed record StoreBundleOption(long Id, string Name, decimal TotalPrice, int AvailableStock, StoreBundleComponent[] Components)
{
    public bool CanPurchase => AvailableStock > 0;
    public string Contents => string.Join("、", Components.Select(item => $"{item.Name} × {item.Quantity}"));
}
public sealed record StoreShippingAddress(string Recipient,string Phone,string Address);
public sealed record StorePickupEntry(string Code);
public sealed record StorePickupBarcode(string EntryCode,string Barcode);
public sealed record StorePickupProduct(int ProductId);
public sealed record StoreCheckoutRequest(Guid RequestId,long Revision,decimal ExpectedTotal,StoreShippingAddress Shipping)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? DeliveryDate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedQuote { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long RedeemPoints { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GrantCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PickupEntryCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Pickup { get; init; }
}
public sealed record StoreCartLine(int ProductId,Guid ProductKey,string Name,decimal UnitPrice,int Quantity,int AvailableStock,bool Published,bool Deleted,bool KeyMatches)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoreLocalProductTerms? LocalTerms { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StorePhysicalGood? PhysicalGood { get; init; }
    public string? PictureUrl { get; init; }
    public long? BundleId { get; init; }
    public StoreBundleComponent[] Components { get; init; } = [];
    public Guid[] AttributeValueIds { get; init; } = [];
    public StoreSelectedAttribute[] Attributes { get; init; } = [];
    public string? PricingProblem { get; init; }
    public string AttributeText => string.Join("、", Attributes.Select(item => $"{item.Attribute}：{item.Value}"));
    public bool AllowsCoupons { get; init; } = true;
    [JsonIgnore]
    internal bool TrackInventory { get; init; } = true;
    public bool SharedStockShortage { get; init; }
    public string Contents => string.Join("、", Components.Select(item => $"{item.Name} × {item.Quantity}"));
    public decimal Total=>decimal.Round(UnitPrice*Quantity,2,MidpointRounding.AwayFromZero);
    public string? Problem=>Deleted||!KeyMatches?"商品或套餐已失效，请移除后重选。":!Published?"商品或套餐中的商品已下架。":AvailableStock<Quantity||SharedStockShortage?"商品或套餐共用库存不足，请调整数量。":PricingProblem;
}
public sealed record StoreCart(long Revision,string CurrencyCode,List<StoreCartLine> Items)
{
    public bool HasPaymentCashier { get; init; }
    public string? CouponCode { get; init; }
    public string? CouponProblem { get; init; }
    public decimal CouponDiscount { get; init; }
    public string? Quote { get; init; }
    public decimal Subtotal=>decimal.Round(Items.Sum(x=>x.Total),2,MidpointRounding.AwayFromZero);
    public decimal Total=>Subtotal-CouponDiscount;
    public bool CanCheckout=>Items.Count>0&&CouponProblem is null&&Items.All(x=>x.Problem is null);
}
public sealed record StoreCartGroup(int ShopId,string ShopName,StoreCart? Cart,string? Error=null,bool HistoryOnly=false)
{
    public bool CanCheckout=>!HistoryOnly&&Error is null&&Cart?.CanCheckout==true;
    public int Quantity=>Cart?.Items.Sum(line=>line.Quantity)??0;
}
public sealed record StoreSelectedAttribute(Guid Id, string Attribute, string Value);
public sealed record StorePhysicalGood(long VersionId, string CategoryCode, string UnitNumberSuffix, string Model, string ConditionNote);
public sealed record StoreLocalProductTerms(string Category, string Specification, int? WeightGrams, string? ShippingPrefix,
    DateOnly? AvailableDate, int? PartProductId, Guid Revision);
public sealed record StoreOrderLine(int ProductId,string ProductName,decimal UnitPrice,int Quantity,decimal Total)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LocalOrderItemId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoreLocalProductTerms? LocalTerms { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StorePhysicalGood? PhysicalGood { get; init; }
    public string? PictureUrl { get; init; }
    public StoreBundleComponent[] Components { get; init; } = [];
    public StoreSelectedAttribute[] Attributes { get; init; } = [];
    public string AttributeText => string.Join("、", Attributes.Select(item => $"{item.Attribute}：{item.Value}"));
    public string Contents => string.Join("、", Components.Select(item => $"{item.Name} × {item.Quantity}"));
}
public sealed record PickupRescheduleProposal(Guid ChangeKey, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
public sealed record PickupRescheduleDecision(Guid ChangeKey, bool? Accepted);
public sealed record PickupRescheduleChange(Guid ChangeKey, DateTime PreviousStartsAt, DateTime PreviousEndsAt,
    DateTime StartsAt, DateTime EndsAt, bool? Accepted);
public sealed record PickupSchedule(string OrderNumber, bool PreparedFood, DateTime StartsAt, DateTime EndsAt,
    string TimeZoneId, bool CanPropose, bool CanDecide, PickupRescheduleChange[] Changes)
{
    public string FormatWindow(DateTime start, DateTime end)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        return $"{TimeZoneInfo.ConvertTimeFromUtc(start, zone):yyyy-MM-dd HH:mm} – {TimeZoneInfo.ConvertTimeFromUtc(end, zone):yyyy-MM-dd HH:mm}";
    }
}

public sealed record StoreOrder(Guid RequestId,string OrderNumber,decimal Total,string CurrencyCode,int OrderStatus,int PaymentStatus,DateTime CreatedOnUtc,string ShippingAddressJson)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PickupSchedule? PickupSchedule { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanViewPickupSchedule { get; init; }
    public bool IsPickupOrder => PickupStatus is not null || FulfillmentCategory is "G08" or "G09" or "G10" or "G11";
    public List<StoreOrderLine> Items {get;init;}=[];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanRepeatPurchase { get; init; }
    public string? CouponCode { get; init; }
    public decimal CouponDiscount { get; init; }
    public DateTime? StockPaymentDeadline { get; init; }
    public string? PayUrl { get; init; }
    public bool CanResumePayment { get; init; }
    public string? PickupStatus { get; init; }
    public bool IsDownload { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsCleaning { get; init; }
    public bool IsMoving { get; init; }
    public bool IsRepair { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanOpenRepairWitness { get; init; }
    public bool IsCrew { get; init; }
    public bool IsDocumentService { get; init; }
    public bool IsReferral { get; init; }
    public bool IsEventRegistration { get; init; }
    public bool IsOccasion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FulfillmentCategory { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsOccasionSupplement { get; init; }
    public bool HasFulfillment => FulfillmentCategory is "S20" or "S21" or "S23" or "S27";
    public bool HasAfterSale => !IsOccasionSupplement && OrderAfterSale.Supports(FulfillmentCategory);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CourierState { get; init; }
    public string? PickupCode { get; init; }
    public string? ElectronicReceiptToken { get; init; }
    public bool HasPickupCode => PickupCode is not null;
    public bool HasElectronicReceipt => ElectronicReceiptToken is not null;
    public bool CanCancelPickup => PickupStatus == "ready";
    public long PointsRedeemed { get; init; }
    public string StatusText => PickupStatus switch
    {
        "ready" => "待核销",
        "completed" => "已完成",
        "refund_pending" => "退款处理中",
        _ => CourierState switch
        {
            "Assigned" => "待取件",
            "PickedUp" => "配送中",
            "Returning" => "退回途中",
            "Returned" => "已退件，待售后处理",
            "CanceledBeforePickup" => "已取消取件，待退款",
            "Delivered" => "已签收",
            "Refunded" => "已退款",
            _ => PaymentText
        }
    };
    private string PaymentText => OrderStatus == 4 ? "已取消" : PaymentStatus switch
    {
        0 when (IsDownload || IsCleaning || IsMoving || IsRepair || IsCrew || IsDocumentService || IsReferral || IsEventRegistration || IsOccasion || CourierState is not null) && StockPaymentDeadline is { } deadline => $"待付款，请于 {deadline.ToLocalTime():HH:mm} 前支付",
        0 when StockPaymentDeadline is { } deadline => $"待付款，库存预留至 {deadline.ToLocalTime():HH:mm}",
        0 => "待付款，库存已预留",
        2 => "已支付",
        _ => "支付状态待确认"
    };
    public bool CanCancel=>OrderStatus==1&&PaymentStatus==0;
    public string ItemsText=>string.Join("\n",Items.Select(x=>$"{x.ProductName} × {x.Quantity}，{x.Total:N2}"));
}
