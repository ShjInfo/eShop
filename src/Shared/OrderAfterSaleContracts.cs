using System.Text.Json.Nodes;

namespace eShop.StoreCommerce;

public enum OrderAfterSaleRole { Buyer, Merchant, Reviewer }
public enum OrderAfterSaleAction { Open, Evidence, Resolve, Close, Refuse, ConfirmShortPickup, ProposeGardenTermination, AcceptGardenTermination, DeclineGardenTermination, ReportMaintenanceFault, RespondMaintenanceFault, ApproveMaintenanceRenewal, CheckoutMaintenanceRenewal }
public sealed record AfterSaleEvidence(string Party, string Statement, DateTimeOffset CreatedOnUtc, Guid? PhotoTransferKey);
public sealed record AfterSalePhoto(Guid TransferKey, string Label, Guid? LineKey = null);
public sealed record AfterSaleMeasurement(int Ordered, int Reported, string Unit);
public sealed record AfterSaleLaundryHandoff(Guid Key,string Label,string Condition, bool Confirmed)
{
    public string Record => $"收衣吊牌 {Label} · {(Confirmed?"客户已确认":"待客户确认")}\n原状 {Condition}\n收衣凭据 {Key:D}";
}
public sealed record AfterSaleLine(Guid Key, string Label, decimal Allocation, bool Accepted, bool CanRetain, bool MustRetain,
    DateTimeOffset? AcceptedAt = null, Guid? ProofKey = null, DateTimeOffset? AppointmentAt = null, int? DeliveryVersion = null,
    bool RevisionRequested = false, AfterSaleMeasurement? Measurement = null, bool IsPickup = false,
    AfterSaleLaundryHandoff? LaundryHandoff = null)
{
    public string? MeasurementRecord
    {
        get
        {
            if (Measurement is not { } quantity) return null;
            var accepted = Accepted ? quantity.Reported : 0;
            var outstanding = quantity.Ordered - accepted;
            var retained = decimal.Round(Allocation * accepted / quantity.Ordered, 2, MidpointRounding.AwayFromZero);
            var record = $"成交 {quantity.Ordered} {quantity.Unit} · {(IsPickup ? "已自取" : "已验收")} {accepted} {quantity.Unit}";
            if (!Accepted && quantity.Reported > 0) record += $" · 已提交 {quantity.Reported} {quantity.Unit}待验收";
            if (outstanding > 0) record += $" · {(IsPickup ? "未自取" : "未验收")} {outstanding} {quantity.Unit}（¥{Allocation - retained:F2}）";
            return record;
        }
    }
    public string DeliveryStatus => IsPickup ? Accepted ? Measurement is { } pickup && pickup.Reported < pickup.Ordered ? "部分已自取" : "已自取" : "未自取"
        : Accepted ? Measurement is { } quantity && quantity.Reported < quantity.Ordered ? "部分已验收" : "已验收"
        : RevisionRequested ? "待返工" : CanRetain || DeliveryVersion.HasValue ? "待验收" : "未履约";
    public string? AcceptanceRecord => AcceptedAt is { } time && ProofKey is { } proof
        ? $"客户{(IsPickup ? "自取" : "验收")}于 {time.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）{(DeliveryVersion is { } version ? $" · 第 {version} 版" : "")} · {(IsPickup ? "自取" : "履约")}凭据 {proof:D}"
        : null;
    public string? AppointmentRecord => AppointmentAt is { } time
        ? $"预约 {time.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）" : null;
}
public sealed record AfterSaleRefundReceipt(Guid RefundKey, decimal Amount, DateTimeOffset? AppliedAt, bool IsSupplement = false);
public sealed record AfterSaleInspection(decimal FeePaid,decimal AddOnPaid,bool HasInspectionReport,bool RepairStarted);
public sealed record AfterSaleFoodHandoff(string OrderedPackaging, string? ActualPackaging, DateTimeOffset? RefusedAt, Guid? RefusalKey,
    int? OrderedPieces = null, int? OfferedPieces = null, int? PickedUpPieces = null, Guid? ShortPickupKey = null)
{
    public string Heading => OrderedPieces.HasValue ? "出餐方式、件数与交接" : "汤面包装与拒收";
    public string PackagingRecord => $"成交约定 {OrderedPackaging} · 柜台登记 {ActualPackaging ?? "尚未登记"}";
    public string? PiecesRecord => OrderedPieces is { } ordered
        ? $"成交 {ordered} 个 · 柜台登记 {(OfferedPieces is { } offered ? $"{offered} 个" : "尚未登记")} · 已自取 {PickedUpPieces ?? 0} 个" : null;
    public string ShortPickupLabel => $"确认实取 {OfferedPieces} 个并发起争议";
    public string? RefusalRecord => RefusedAt is { } time
        ? $"客户已拒收 · {time.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）" : null;
}

public sealed record AfterSaleGardenSlot(Guid LineKey, DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal Allocation)
{
    public string Record => $"{StartsAt.ToOffset(TimeSpan.FromHours(8)):MM-dd HH:mm}–{EndsAt.ToOffset(TimeSpan.FromHours(8)):HH:mm}（北京时间） · ¥{Allocation:F2}";
}
public sealed record AfterSaleGardenTermination(Guid? AgreementKey, string? Reason, string Status, decimal RefundAmount,
    AfterSaleGardenSlot[] Retained, AfterSaleGardenSlot[] Released, Guid? RefundKey, DateTimeOffset? RefundedAt,
    bool CanPropose, bool CanDecide)
{
    public string StatusLabel => Status switch
    {
        "Pending" => "待客户确认",
        "Declined" => "客户已拒绝，原档期保留",
        "Accepted" when RefundedAt.HasValue => "剩余档期已释放，原路退款已确认",
        "Accepted" => "剩余档期已释放，等待原路退款",
        _ => "待商家提出"
    };
}

public sealed record AfterSaleMaintenanceFault(Guid FaultKey,string Equipment,string Description,DateTimeOffset OpenedAt,
    DateTimeOffset DueAt,DateTimeOffset? RespondedAt,string? Response,string? ResponseKind,DateTimeOffset? ScheduledVisitAt,
    DateTimeOffset? OverdueRecordedAt,string Status,long ElapsedSeconds,long OverdueSeconds)
{
    public string StatusLabel => Status switch
    {
        "AwaitingResponse" => "待首次响应",
        "Overdue" => "已超时，待首次响应",
        "RespondedOnTime" => "已按时首次响应",
        "RespondedLate" => "首次响应已超时",
        _ => Status
    };
    public string Timing => $"报修 {AfterSaleMaintenance.Time(OpenedAt)} · 首响截止 {AfterSaleMaintenance.Time(DueAt)}";
    public string Elapsed => $"首响用时 {Duration(ElapsedSeconds)}" + (OverdueSeconds>0 ? $" · 超时 {Duration(OverdueSeconds)}" : "");
    public string? ResponseRecord => RespondedAt is { } responseAt
        ? $"{(ResponseKind=="Dispatch"?"上门安排":"远程处置")} · {AfterSaleMaintenance.Time(responseAt)} · {Response}" +
            (ScheduledVisitAt is { } visit ? $" · 预约 {AfterSaleMaintenance.Time(visit)}" : "") : null;
    public string? OverdueRecord => OverdueRecordedAt is { } at ? $"超时留痕 {AfterSaleMaintenance.Time(at)}" : null;

    private static string Duration(long seconds) => $"{seconds/3600} 小时 {seconds/60%60} 分 {seconds%60} 秒";
}

public sealed record AfterSaleMaintenanceRenewal(Guid QuoteKey,DateTimeOffset PeriodStart,DateTimeOffset DueAt,decimal Total,int ResponseHours,
    DateTimeOffset? ApprovedAt,Guid? OrderKey,decimal Paid,AfterSaleGardenSlot[] Visits)
{
    public string Status => Paid>0 ? "下月订单已付款" : OrderKey.HasValue ? "下月订单待付款" :
        ApprovedAt.HasValue ? "下月报价已确认，待创建续单" : "下月报价待确认";
}

public sealed record AfterSaleMaintenance(DateTimeOffset PeriodStart,DateTimeOffset DueAt,int ResponseHours,Guid? PreviousOrderKey,
    bool CanReport,bool CanRespond,AfterSaleMaintenanceRenewal? Renewal,AfterSaleMaintenanceFault[] Faults)
{
    public static string Time(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss") + "（北京时间）";
}

public sealed record AfterSaleTranscriptSource(int? Seconds,int? Minutes,DateTimeOffset AccessUntil,DateTimeOffset? PurgedAt,
    bool Expired,bool WorkerAccessRevoked)
{
    public string Duration => Seconds is { } seconds ? $"{seconds} 秒" : Minutes is { } minutes ? $"{minutes} 分钟" : "见成交明细";
    public string Status => PurgedAt.HasValue ? "原录音已到期，在线副本已清理" : Expired ? "原录音已到期，访问已停止" :
        WorkerAccessRevoked ? "商家访问授权已撤销" : "原录音授权有效";
}

public sealed record OrderAfterSaleView(Guid OrderKey, string Category, string OrderNumber, decimal Paid, decimal Frozen,
    Guid? CaseId, string? Reason, string? Decision, decimal? ApprovedRefund, Guid? RefundKey, DateTimeOffset? RefundedAt,
    bool Closed, bool CanOpen, bool CanResolve, bool CanClose, bool RequiresPhotoReview,
    AfterSaleEvidence[] Evidence, AfterSalePhoto[] Photos, AfterSaleLine[] Lines, DateTimeOffset? ReviewNotBefore = null,
    bool? HasVerifiedDelegationReceipt = null, AfterSaleRefundReceipt[]? RefundReceipts = null,
    bool ExpiredGardenDispute = false, AfterSaleFoodHandoff? FoodHandoff = null, decimal CleaningSupplementPaid = 0m,
    decimal LaundrySupplementPaid = 0m, decimal LaundrySupplementFrozen = 0m, AfterSaleInspection? Inspection = null,
    AfterSaleGardenTermination? GardenTermination = null, AfterSaleMaintenance? Maintenance = null, AfterSaleTranscriptSource? TranscriptSource = null)
{
    public string? DelegationReceiptStatus => HasVerifiedDelegationReceipt switch
    {
        true => "已有递交回执",
        false => "缺少有效递交回执，代递明细无法结算。",
        null => null
    };
    public bool CanGiveEvidence => CaseId.HasValue && Decision is null;
    public string PhotoReviewPrompt => Category == "S23" ? "我已核对本单点位照片和验收记录" : "我已核对接管和归还照片";
    public string Status => Closed ? "已结案" : RefundedAt.HasValue ? "原路退款已确认，待结案"
        : Decision is not null ? "已裁定，等待原路退款" : CaseId.HasValue ? "争议处理中" : "尚无争议";
}

public static class OrderAfterSale
{
    public static bool Supports(string? category) => category is "G08" or "G09" or "G10" or "G11" or "S19" or "S20" or "S21" or "S22" or "S23" or "S24" or "S26" or "S27" or "S28" or "S29" or "S30" or "S31" or "S32";
    public static string RolePath(OrderAfterSaleRole role) => role.ToString().ToLowerInvariant();

    private static string OrderPath(int shop, Guid order, OrderAfterSaleRole role) => role switch
    {
        OrderAfterSaleRole.Buyer => $"api/hosted-shops/{shop}/commerce/orders/{order:D}/dispute",
        OrderAfterSaleRole.Merchant => $"api/hosted-shops/{shop}/api/order-disputes/{order:D}",
        OrderAfterSaleRole.Reviewer => $"api/hosted-shops/{shop}/api/order-dispute-review/{order:D}",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    public static string ViewPath(int shop, Guid order, OrderAfterSaleRole role) => $"{OrderPath(shop, order, role)}/workspace";

    public static string PhotoPath(int shop, Guid order, Guid transfer, OrderAfterSaleRole role, Guid? point = null) => role switch
    {
        OrderAfterSaleRole.Reviewer when point is { } line => $"api/hosted-shops/{shop}/api/occasion-review/{order:D}/lines/{line:D}/inspection-photo/{transfer:D}",
        OrderAfterSaleRole.Reviewer => $"api/hosted-shops/{shop}/api/occasion-review/{order:D}/boarding/transfers/{transfer:D}/photo",
        OrderAfterSaleRole.Merchant => $"{ViewPath(shop,order,role)}/photos/{transfer:D}",
        _ => ServiceFulfillment.BoardingPhotoPath(shop, order, transfer)
    };

    public static (string Path, JsonObject Body) Command(int shop, Guid order, OrderAfterSaleRole role,
        OrderAfterSaleAction action, string? text, Guid requestId, Guid? photo = null,
        Guid[]? retain = null, Guid[]? checkedTransfers = null, Guid? refundKey = null, string? category = null, Guid? handoffKey = null,
        int? pieces = null, decimal? expectedRefund = null)
    {
        var path = OrderPath(shop, order, role);
        return action switch
        {
            OrderAfterSaleAction.ProposeGardenTermination when role == OrderAfterSaleRole.Merchant && expectedRefund is > 0 =>
                ($"api/hosted-shops/{shop}/api/occasion/orders/{order:D}/garden-terminations",
                    new() { ["agreementKey"] = requestId, ["reason"] = text, ["expectedRefund"] = expectedRefund.Value }),
            OrderAfterSaleAction.AcceptGardenTermination or OrderAfterSaleAction.DeclineGardenTermination
                when role == OrderAfterSaleRole.Buyer && expectedRefund is > 0 =>
                ($"api/hosted-shops/{shop}/commerce/occasion-orders/{order:D}/garden-terminations/{requestId:D}",
                    new() { ["accepted"] = action == OrderAfterSaleAction.AcceptGardenTermination, ["expectedRefund"] = expectedRefund.Value }),
            OrderAfterSaleAction.Open when role == OrderAfterSaleRole.Buyer => (path, new() { ["reason"] = text }),
            OrderAfterSaleAction.Refuse when role == OrderAfterSaleRole.Buyer && handoffKey is { } handoff =>
                ($"api/hosted-shops/{shop}/commerce/occasion-orders/{order:D}/hot-dish/refuse", new() { ["key"] = handoff.ToString("D") }),
            OrderAfterSaleAction.ConfirmShortPickup when role == OrderAfterSaleRole.Buyer && handoffKey is { } pickup && pieces is > 0 =>
                ($"api/hosted-shops/{shop}/commerce/occasion-orders/{order:D}/hot-dish/pickup",
                    new() { ["key"] = pickup.ToString("D"), ["pieces"] = pieces.Value }),
            OrderAfterSaleAction.Evidence when role != OrderAfterSaleRole.Reviewer => ($"{path}/evidence",
                new() { ["requestId"] = requestId, ["statement"] = text, ["photoTransferKey"] = photo?.ToString("D") }),
            OrderAfterSaleAction.Resolve when role == OrderAfterSaleRole.Reviewer && category == "S22" =>
                ($"api/hosted-shops/{shop}/api/document-review/{order:D}/resolve", new() { ["retain"] = Keys(retain), ["reason"] = text }),
            OrderAfterSaleAction.Resolve when role == OrderAfterSaleRole.Reviewer && category == "S28" =>
                ($"api/hosted-shops/{shop}/api/repair-refunds/{order:D}/inspection", new() { ["retain"] = Keys(retain), ["reason"] = text }),
            OrderAfterSaleAction.Resolve when role == OrderAfterSaleRole.Reviewer => ($"api/hosted-shops/{shop}/api/occasion-review/{order:D}/resolve",
                new() { ["retain"] = Keys(retain), ["reason"] = text, ["checkedTransfers"] = Keys(checkedTransfers) }),
            OrderAfterSaleAction.Close when role == OrderAfterSaleRole.Reviewer => ($"{path}/refund",
                new() { ["refundKey"] = refundKey?.ToString("D") }),
            _ => throw new InvalidOperationException("当前角色无法执行此售后操作。")
        };
    }

    public static (string Path, JsonObject Body) MaintenanceCommand(int shop,Guid order,OrderAfterSaleRole role,OrderAfterSaleAction action,
        Guid request,Guid? target=null,string? text=null,string? kind=null,DateTimeOffset? visit=null,decimal? total=null)
    {
        var root=$"api/hosted-shops/{shop}";
        return action switch
        {
            OrderAfterSaleAction.ReportMaintenanceFault when role==OrderAfterSaleRole.Buyer =>
                ($"{root}/commerce/occasion-orders/{order:D}/maintenance-faults",new(){["faultKey"]=request,["equipment"]=kind,["description"]=text}),
            OrderAfterSaleAction.RespondMaintenanceFault when role==OrderAfterSaleRole.Merchant && target is { } fault =>
                ($"{root}/api/occasion/orders/{order:D}/maintenance-faults/{fault:D}/respond",
                    new(){["responseKind"]=kind,["response"]=text,["scheduledVisitAt"]=visit?.ToString("O")}),
            OrderAfterSaleAction.ApproveMaintenanceRenewal when role==OrderAfterSaleRole.Buyer && target is { } quote && total is >0 =>
                ($"{root}/commerce/occasion-quotes/{quote:D}/approve",new(){["expectedTotal"]=total.Value}),
            OrderAfterSaleAction.CheckoutMaintenanceRenewal when role==OrderAfterSaleRole.Buyer && target is { } quote && total is >0 =>
                ($"{root}/commerce/occasion-quotes/{quote:D}/checkout",new(){["requestId"]=request,["expectedTotal"]=total.Value}),
            _ => throw new InvalidOperationException("当前角色无法办理此月度巡检操作。")
        };
    }

    public static DateTimeOffset? ParseMaintenanceVisit(string? input) =>
        DateTime.TryParseExact(input,"yyyy-MM-ddTHH:mm",System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,out var at) ? new DateTimeOffset(at,TimeSpan.FromHours(8)) : null;

    private static JsonArray Keys(Guid[]? keys) =>
        new((keys ?? []).Select(key => (JsonNode?)JsonValue.Create(key)).ToArray());
}
