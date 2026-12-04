using System.Text.Json.Nodes;

namespace eShop.StoreCommerce;

public sealed record ServiceFulfillmentOrder(Guid OrderKey, string Category, decimal Paid, string State, bool Disputed,
    DateTimeOffset DueAt, DateTimeOffset? AuthorizationUntil, bool HasMaterial, Guid? MaterialKey, Guid? ReceiptKey, ServiceFulfillmentLine[] Lines)
{
    public string Title => Category == "S20" ? "代递材料" : "门店巡检";
    public bool Active => Paid > 0 && State == "Open" && !Disputed;
}

public sealed record ServiceFulfillmentLine(Guid LineKey, string Terms, Guid? HandoffKey, bool Confirmed, bool Worked,
    Guid? PhotoKey, Guid? ProofKey, string? Evidence, bool Accepted);

public enum FulfillmentAction { Material, Handoff, Confirm, Work, Receipt, Photo, Report, Accept, Settle }

public sealed record FulfillmentStep(FulfillmentAction Action, string Label, Guid? Line = null)
{
    public string? FileTypes => Action switch
    {
        FulfillmentAction.Material or FulfillmentAction.Receipt => ".pdf,.txt",
        FulfillmentAction.Photo => ".png,.jpg,.jpeg",
        _ => null
    };
    public bool NeedsReport => Action == FulfillmentAction.Report;
}

public static class ServiceFulfillment
{
    public const int DocumentLimit = 1024 * 1024;
    public const int PhotoLimit = 4 * 1024 * 1024;

    public static string Root(int shop, Guid order, bool worker) =>
        $"api/hosted-shops/{shop}/{(worker ? "api/occasion/orders" : "commerce/occasion-orders")}/{order:D}";

    public static IEnumerable<FulfillmentStep> Steps(ServiceFulfillmentOrder order, bool worker)
    {
        if (!order.Active) yield break;
        var delegation = order.Category == "S20";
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
                if (!line.HandoffKey.HasValue) yield return new(FulfillmentAction.Handoff, "登记交接", line.LineKey);
                else if (line.Confirmed && !line.Worked) yield return new(FulfillmentAction.Work, "登记作业", line.LineKey);
                else if (line.Worked && !line.ProofKey.HasValue)
                {
                    if (delegation && !order.ReceiptKey.HasValue) yield return new(FulfillmentAction.Receipt, "上传递交回执", line.LineKey);
                    else if (!delegation && !line.PhotoKey.HasValue) yield return new(FulfillmentAction.Photo, "上传点位照片", line.LineKey);
                    else yield return new(FulfillmentAction.Report, delegation ? "提交递交成果" : "提交点位报告", line.LineKey);
                }
            }
            else if (line.HandoffKey.HasValue && !line.Confirmed) yield return new(FulfillmentAction.Confirm, "确认交接", line.LineKey);
            else if (line.ProofKey.HasValue && (!delegation || order.ReceiptKey.HasValue))
                yield return new(FulfillmentAction.Accept, "确认验收", line.LineKey);
        }
        if (!worker && order.Lines.Length > 0 && order.Lines.All(line => line.Accepted))
            yield return new(FulfillmentAction.Settle, "确认完成并结算");
    }

    public static string FilePath(int shop, Guid order, bool worker, Guid key, Guid? line) => line is {} point
        ? $"{Root(shop, order, false)}/lines/{point:D}/inspection-photo/{key:D}"
        : $"{Root(shop, order, worker)}/delegation-files/{key:D}";

    public static (string Path, JsonObject Payload) Command(int shop, ServiceFulfillmentOrder order, bool worker,
        FulfillmentAction action, Guid? lineKey, Guid request, string? note, byte[]? bytes, string? filename, bool authorized)
    {
        var step = Steps(order, worker).FirstOrDefault(item => item.Action == action && item.Line == lineKey)
            ?? throw new InvalidOperationException("本单状态已变，请刷新后核对可办理事项。");
        var path = Root(shop, order.OrderKey, worker);
        var customerPath = Root(shop, order.OrderKey, false);
        var line = order.Lines.SingleOrDefault(item => item.LineKey == lineKey);
        var linePath = $"{path}/lines/{lineKey:D}";
        var customerLine = $"{customerPath}/lines/{lineKey:D}";
        if (step.FileTypes is not null)
        {
            if (bytes is not { Length: > 0 } || bytes.Length > (action == FulfillmentAction.Photo ? PhotoLimit : DocumentLimit))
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
        return action switch
        {
            FulfillmentAction.Handoff => ($"{linePath}/handoff", new() { ["key"] = request, ["label"] = $"交接-{request:N}",
                ["note"] = order.Category == "S20" ? "核对本单递交材料" : "核对本单巡检点位" }),
            FulfillmentAction.Confirm => ($"{customerLine}/handoff/{line!.HandoffKey:D}/confirm", new()),
            FulfillmentAction.Work => ($"{linePath}/work", new() { ["key"] = request, ["note"] = order.Category == "S20" ? "登记材料递交" : "登记点位巡检" }),
            FulfillmentAction.Report when !string.IsNullOrWhiteSpace(note) && note.Length <= 500 =>
                ($"{customerLine}/proof", new() { ["proofKey"] = request, ["unitsDelivered"] = 1, ["evidence"] = note.Trim(),
                    ["receiptReference"] = order.ReceiptKey?.ToString("D"), ["inspectionPhotoKey"] = line?.PhotoKey?.ToString("D") }),
            FulfillmentAction.Report => throw new InvalidOperationException("请填写 500 字以内的履约结果。"),
            FulfillmentAction.Accept => ($"{customerLine}/accept", new() { ["proofKey"] = line!.ProofKey!.Value }),
            _ => ($"{customerPath}/settle", new())
        };
    }
}
