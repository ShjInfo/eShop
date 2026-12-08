using System.Text.Json.Nodes;

namespace eShop.StoreCommerce;

public sealed record ServiceFulfillmentOrder(Guid OrderKey, string Category, decimal Paid, string State, bool Disputed,
    DateTimeOffset DueAt, DateTimeOffset? AuthorizationUntil, bool HasMaterial, Guid? MaterialKey, Guid? ReceiptKey, ServiceFulfillmentLine[] Lines,
    DateTimeOffset? AuthorizationConfirmedAt = null, ServiceBoardingView? Boarding = null,
    bool BoardingAuthorizationOpen = false, bool BoardingIntakeOpen = false, bool IsSupplement = false)
{
    public string Title => Category switch { "S20" => "代递材料", "S21" => "上门照护", "S27" => "宠物寄养", _ => "门店巡检" };
    public bool Active => Paid > 0 && State == "Open" && !Disputed;
}

public sealed record ServiceFulfillmentLine(Guid LineKey, string Terms, Guid? HandoffKey, bool Confirmed, bool Worked,
    Guid? PhotoKey, Guid? ProofKey, string? Evidence, bool Accepted, DateTimeOffset StartsAt, DateTimeOffset EndsAt,
    bool CanReadVisitAccess = false, bool CanVisit = false, bool CanReportVisit = false);

public sealed record ServiceVisitAccess(string VisitAddress, Guid KeyHandoffReference, int AvailableMilliseconds);
public sealed record ServiceBoardingView(Guid PetKey, string Scope, Guid? IntakeKey, string? IntakeCondition,
    Guid? IntakeEvidenceKey, bool IntakeConfirmed, Guid? ReturnKey, string? ReturnCondition, Guid? ReturnEvidenceKey,
    bool ReturnConfirmed, Guid? ReturnPickupKey, Guid? PickupKey, bool PickupValid, bool HasIntakePhoto, bool HasReturnPhoto);
public sealed record ServiceBoardingPickup(Guid TransferKey, Guid PetKey, string Condition, Guid EvidenceKey, DateTimeOffset? ConfirmedAt,
    DateTimeOffset AuthorizedUntil, bool HasPhoto, int AvailableMilliseconds);

public enum FulfillmentAction { Material, Handoff, Confirm, Work, Receipt, Photo, Report, Accept, Settle,
    BoardAuthorize, BoardIntake, BoardConfirmIntake, BoardDay, BoardReturn, BoardConfirmReturn, BoardDelegate, BoardRevoke }

public sealed record FulfillmentField(string Key, string Label, bool Required = true);

public sealed record FulfillmentStep(FulfillmentAction Action, string Label, Guid? Line = null)
{
    public string? FileTypes => Action switch
    {
        FulfillmentAction.Material or FulfillmentAction.Receipt => ".pdf,.txt",
        FulfillmentAction.Photo or FulfillmentAction.BoardIntake or FulfillmentAction.BoardReturn => ".png,.jpg,.jpeg",
        _ => null
    };
    public bool NeedsReport => Action == FulfillmentAction.Report;
    public FulfillmentField[] Fields => Action switch
    {
        FulfillmentAction.BoardAuthorize => [new("pet", "宠物档案编号"), new("scope", "授权照护范围")],
        FulfillmentAction.BoardIntake or FulfillmentAction.BoardReturn => [new("condition", "宠物状况和随身用品")],
        FulfillmentAction.BoardDay => [new("feeding", "喂养记录"), new("care", "照护记录"), new("condition", "当天状态"), new("evidence", "照护凭据编号")],
        FulfillmentAction.BoardDelegate => [new("delegate", "代接会员人员编号"),
            new("expires", "代接截止（北京时间，年-月-日 时:分，留空为订单到期）", false)],
        _ => []
    };
}

public static class ServiceFulfillment
{
    public const int DocumentLimit = 1024 * 1024;
    public const int PhotoLimit = 4 * 1024 * 1024;

    public static string Root(int shop, Guid order, bool worker) =>
        $"api/hosted-shops/{shop}/{(worker ? "api/occasion/orders" : "commerce/occasion-orders")}/{order:D}";

    public static string ViewPath(int shop, Guid order, bool worker) =>
        $"{Root(shop, order, false)}/fulfillment?assigned={worker.ToString().ToLowerInvariant()}";

    public static string DelegationAssignedPath(int shop, Guid order) => $"api/hosted-shops/{shop}/api/delegation-assigned/{order:D}";

    public static string VisitAccessPath(int shop, Guid order, Guid line) =>
        $"{Root(shop, order, false)}/lines/{line:D}/visit-access";

    public static string BoardingPickupPath(int shop, Guid order, Guid transfer) =>
        $"{Root(shop, order, false)}/boarding/return/{transfer:D}/pickup";

    public static string BoardingPhotoPath(int shop, Guid order, Guid transfer, bool pickup = false) =>
        pickup ? $"{BoardingPickupPath(shop, order, transfer)}/photo" : $"{Root(shop, order, false)}/boarding/transfers/{transfer:D}/photo";

    public static int FileLimit(FulfillmentAction action) =>
        action is FulfillmentAction.Photo or FulfillmentAction.BoardIntake or FulfillmentAction.BoardReturn ? PhotoLimit : DocumentLimit;

    public static HttpMethod Method(FulfillmentAction action) =>
        action == FulfillmentAction.BoardRevoke ? HttpMethod.Delete : HttpMethod.Post;

    public static IEnumerable<FulfillmentStep> Steps(ServiceFulfillmentOrder order, bool worker)
    {
        if (order.Category == "S27")
        {
            foreach (var step in BoardingSteps(order, worker)) yield return step;
            yield break;
        }
        if (!order.Active) yield break;
        var delegation = order.Category == "S20";
        var care = order.Category == "S21";
        if (delegation && !order.HasMaterial)
        {
            if (!worker) yield return new(FulfillmentAction.Material, "授权并上传材料");
            yield break;
        }
        foreach (var line in order.Lines)
        {
            if (line.Accepted) continue;
            if (worker)
            {
                if (!line.HandoffKey.HasValue && (!care || line.CanVisit))
                    yield return new(FulfillmentAction.Handoff, care ? "到访登记钥匙交接" : "登记交接", line.LineKey);
                else if (line.Confirmed && !line.Worked && (!care || line.CanVisit))
                    yield return new(FulfillmentAction.Work, care ? "登记本次照护" : "登记作业", line.LineKey);
                else if (line.Worked && !line.ProofKey.HasValue)
                {
                    if (delegation && !order.ReceiptKey.HasValue) yield return new(FulfillmentAction.Receipt, "上传递交回执", line.LineKey);
                    else if (care)
                    {
                        if (line.CanReportVisit) yield return new(FulfillmentAction.Report, "提交照护记录", line.LineKey);
                    }
                    else if (!delegation && !line.PhotoKey.HasValue) yield return new(FulfillmentAction.Photo, "上传点位照片", line.LineKey);
                    else yield return new(FulfillmentAction.Report, delegation ? "提交递交成果" : "提交点位报告", line.LineKey);
                }
            }
            else if (line.HandoffKey.HasValue && !line.Confirmed && (!care || line.CanVisit))
                yield return new(FulfillmentAction.Confirm, care ? "确认钥匙交接" : "确认交接", line.LineKey);
            else if (line.ProofKey.HasValue && (!delegation || order.ReceiptKey.HasValue))
                yield return new(FulfillmentAction.Accept, "确认验收", line.LineKey);
        }
        if (!worker && order.Lines.Length > 0 && order.Lines.All(line => line.Accepted))
            yield return new(FulfillmentAction.Settle, "确认完成并结算");
    }

    public static string FilePath(int shop, Guid order, bool worker, Guid key, Guid? line) => line is {} point
        ? $"{Root(shop, order, false)}/lines/{point:D}/inspection-photo/{key:D}"
        : $"{(worker ? DelegationAssignedPath(shop, order) : Root(shop, order, false))}/delegation-files/{key:D}";

    public static (string Path, JsonObject Payload) Command(int shop, ServiceFulfillmentOrder order, bool worker,
        FulfillmentAction action, Guid? lineKey, Guid request, string? note, byte[]? bytes, string? filename, bool authorized,
        IReadOnlyDictionary<string, string>? values = null)
    {
        var step = Steps(order, worker).FirstOrDefault(item => item.Action == action && item.Line == lineKey)
            ?? throw new InvalidOperationException("本单状态已变，请刷新后核对可办理事项。");
        var path = worker && order.Category == "S20" ? DelegationAssignedPath(shop, order.OrderKey) : Root(shop, order.OrderKey, worker);
        var customerPath = Root(shop, order.OrderKey, false);
        if (order.Category == "S27" && action is not (FulfillmentAction.Accept or FulfillmentAction.Settle))
            return BoardingCommand($"{customerPath}/boarding", order, action, lineKey, request, values, bytes, filename);
        var line = order.Lines.SingleOrDefault(item => item.LineKey == lineKey);
        var linePath = $"{path}/lines/{lineKey:D}";
        var customerLine = $"{customerPath}/lines/{lineKey:D}";
        if (step.FileTypes is not null)
        {
            if (bytes is not { Length: > 0 } || bytes.Length > FileLimit(action))
                throw new InvalidOperationException("请选择规定大小以内的文件。");
            var type = Path.GetExtension(filename)?.ToLowerInvariant() switch
            {
                ".pdf" when action != FulfillmentAction.Photo => "application/pdf",
                ".txt" when action != FulfillmentAction.Photo => "text/plain",
                ".png" when action == FulfillmentAction.Photo => "image/png",
                ".jpg" or ".jpeg" when action == FulfillmentAction.Photo => "image/jpeg",
                _ => throw new InvalidOperationException("文件类型不符合要求。")
            };
            if (action == FulfillmentAction.Material && !authorized)
                throw new InvalidOperationException("请先确认授权本单承办人查看材料。");
            var payload = new JsonObject { ["mediaType"] = type, ["content"] = Convert.ToBase64String(bytes) };
            if (action == FulfillmentAction.Photo)
            {
                payload["photoKey"] = request;
                return ($"{customerLine}/inspection-photo", payload);
            }
            payload["fileKey"] = request;
            if (action == FulfillmentAction.Material) payload["authorizeWorker"] = authorized;
            return ($"{path}/delegation-files/{(action == FulfillmentAction.Material ? "material" : "receipt")}", payload);
        }
        var care = order.Category == "S21";
        return action switch
        {
            FulfillmentAction.Handoff => (care ? $"{customerLine}/visit-check-in" : $"{linePath}/handoff",
                new() { ["key"] = request, ["label"] = $"交接-{request:N}",
                    ["note"] = care ? "到访核对本单钥匙交接" : order.Category == "S20" ? "核对本单递交材料" : "核对本单巡检点位" }),
            FulfillmentAction.Confirm => ($"{customerLine}/handoff/{line!.HandoffKey:D}/confirm", new()),
            FulfillmentAction.Work => (care ? $"{customerLine}/visit-work" : $"{linePath}/work",
                new() { ["key"] = request, ["note"] = care ? "按约定执行本次到访照护" : order.Category == "S20" ? "登记材料递交" : "登记点位巡检" }),
            FulfillmentAction.Report when !string.IsNullOrWhiteSpace(note) && note.Length <= 500 =>
                ($"{customerLine}/proof", new() { ["proofKey"] = request, ["unitsDelivered"] = 1, ["evidence"] = note.Trim(),
                    ["receiptReference"] = order.ReceiptKey?.ToString("D"), ["inspectionPhotoKey"] = line?.PhotoKey?.ToString("D") }),
            FulfillmentAction.Report => throw new InvalidOperationException("请填写 500 字以内的履约结果。"),
            FulfillmentAction.Accept => ($"{customerLine}/accept", new() { ["proofKey"] = line!.ProofKey!.Value }),
            _ => ($"{customerPath}/settle", new())
        };
    }

    private static IEnumerable<FulfillmentStep> BoardingSteps(ServiceFulfillmentOrder order, bool worker)
    {
        if (order.Paid <= 0 || order.State != "Open") yield break;
        var custody = order.Boarding;
        if (custody is null)
        {
            if (!worker && order.BoardingAuthorizationOpen && !order.Disputed)
                yield return new(FulfillmentAction.BoardAuthorize, "确认接管授权");
            yield break;
        }
        if (!custody.IntakeConfirmed)
        {
            if (order.BoardingIntakeOpen && !order.Disputed)
            {
                if (worker && !custody.IntakeKey.HasValue) yield return new(FulfillmentAction.BoardIntake, "上传原状照片并提交接管");
                if (!worker && custody.IntakeKey.HasValue) yield return new(FulfillmentAction.BoardConfirmIntake, "确认接管清单");
            }
            yield break;
        }
        if (!custody.ReturnKey.HasValue)
        {
            if (worker && (!custody.PickupKey.HasValue || custody.PickupValid))
                yield return new(FulfillmentAction.BoardReturn, "上传归还照片并提交清单");
            else if (!worker && !order.Disputed)
            {
                if (custody.PickupKey.HasValue) yield return new(FulfillmentAction.BoardRevoke, "撤销代接授权");
                else yield return new(FulfillmentAction.BoardDelegate, "确认代接授权");
            }
        }
        else if (!custody.ReturnConfirmed && !worker)
        {
            if (!custody.ReturnPickupKey.HasValue) yield return new(FulfillmentAction.BoardConfirmReturn, "本人确认归还");
            else if (!order.Disputed) yield return new(FulfillmentAction.BoardRevoke, "撤销代接并收回本次归还凭据");
        }
        if (order.Disputed) yield break;
        foreach (var line in order.Lines)
        {
            if (worker && line.CanReportVisit && !line.ProofKey.HasValue)
                yield return new(FulfillmentAction.BoardDay, "提交本日照护", line.LineKey);
            else if (!worker && line.ProofKey.HasValue && !line.Accepted)
                yield return new(FulfillmentAction.Accept, "验收本日照护", line.LineKey);
        }
        if (!worker && custody.ReturnConfirmed && order.Lines.All(line => !line.CanReportVisit || line.Accepted))
            yield return new(FulfillmentAction.Settle, "办理寄养结算及未履约退款");
    }

    private static (string Path, JsonObject Payload) BoardingCommand(string path, ServiceFulfillmentOrder order,
        FulfillmentAction action, Guid? line, Guid request, IReadOnlyDictionary<string, string>? values, byte[]? bytes, string? filename)
    {
        var custody = order.Boarding;
        return action switch
        {
            FulfillmentAction.BoardAuthorize => ($"{path}/authorization", new() { ["authorizationKey"] = request,
                ["petKey"] = Key("pet"), ["scope"] = Text("scope", 500), ["authorizedUntil"] = order.DueAt }),
            FulfillmentAction.BoardIntake or FulfillmentAction.BoardReturn => Transfer(),
            FulfillmentAction.BoardConfirmIntake => ($"{path}/intake/{custody!.IntakeKey:D}/confirm", new()),
            FulfillmentAction.BoardConfirmReturn => ($"{path}/return/{custody!.ReturnKey:D}/confirm", new()),
            FulfillmentAction.BoardDay => ($"{path}/days/{line:D}", new() { ["proofKey"] = request, ["feeding"] = Text("feeding", 350),
                ["care"] = Text("care", 350), ["condition"] = Text("condition", 350), ["evidenceKey"] = Key("evidence") }),
            FulfillmentAction.BoardDelegate => ($"{path}/pickup-authorization", new() { ["authorizationKey"] = request,
                ["delegatePersonId"] = Key("delegate"), ["authorizedUntil"] = PickupExpiry() }),
            FulfillmentAction.BoardRevoke => ($"{path}/pickup-authorization/{custody!.PickupKey:D}", new()),
            _ => throw new InvalidOperationException("请刷新并核对本单寄养进度。")
        };

        (string Path, JsonObject Payload) Transfer()
        {
            var media = Path.GetExtension(filename)?.ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => null
            };
            if (media is null || bytes is not { Length: > 0 and <= PhotoLimit })
                throw new InvalidOperationException("请选择不超过 4 MiB 的 JPEG 或 PNG 交接照片。");
            var returning = action == FulfillmentAction.BoardReturn;
            return ($"{path}/{(returning ? "return" : "intake")}", new() { ["key"] = request,
                ["petKey"] = custody!.PetKey, ["condition"] = Text("condition", 900), ["evidenceKey"] = request,
                ["pickupAuthorizationKey"] = returning ? custody.PickupKey?.ToString("D") : null,
                ["photoMediaType"] = media, ["photoContent"] = Convert.ToBase64String(bytes) });
        }

        DateTimeOffset PickupExpiry()
        {
            var text = values?.GetValueOrDefault("expires")?.Trim();
            if (string.IsNullOrEmpty(text)) return order.DueAt;
            return DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var local) ? new DateTimeOffset(local, TimeSpan.FromHours(8))
                : throw new InvalidOperationException("请按年-月-日 时:分填写北京时间。");
        }

        string Text(string key, int max)
        {
            var text = values?.GetValueOrDefault(key)?.Trim();
            return text is { Length: > 0 } && text.Length <= max ? text : throw new InvalidOperationException("请完整填写本次寄养和交接信息。");
        }
        Guid Key(string key) => Guid.TryParse(Text(key, 64), out var value) && value != Guid.Empty ? value
            : throw new InvalidOperationException("请填写有效的档案、人员或凭据编号。");
    }
}
