using System.Globalization;

namespace eShop.Shop.API;

public sealed record InventoryPrintRow(string Name, string Detail, decimal Quantity, decimal? UnitPrice, decimal? Amount);
public sealed record InventoryPrintLabel(string Key, long ProductId, string Name, string? Sku, string? Unit,
    string? BatchNo = null, DateOnly? ProductionDate = null, DateOnly? ExpiryDate = null, Guid? ReceiptLine = null);
public sealed record InventoryPrintDocument(int ShopId, string ShopName, string Kind, long Id, string Number,
    string Title, string Status, DateTimeOffset OccurredOnUtc, IReadOnlyList<string> Facts,
    IReadOnlyList<InventoryPrintRow> Rows, IReadOnlyList<InventoryPrintLabel> Labels,
    decimal? Subtotal = null, decimal? Tax = null, decimal? Total = null, string Currency = "CNY")
{
    public string Qr => InventoryPrintCode.Encode(ShopId, Kind, Id);
    public string LabelQr(InventoryPrintLabel label) => Labels.Contains(label)
        ? InventoryPrintCode.Encode(ShopId, "product", label.ProductId, label.ReceiptLine)
        : throw new ArgumentException("标签不属于当前单据。");
    public InventoryPrintLabel? MatchCode(string value)
    {
        var code = InventoryPrintCode.Parse(value, ShopId);
        if (code.Kind == "product")
            return Labels.FirstOrDefault(x => x.ProductId == code.Id && x.ReceiptLine == code.Line)
                ?? throw new FormatException("标签不属于当前单据中的商品或批次，请打开对应原单核对。");
        if (code.Kind != Kind || code.Id != Id)
            throw new FormatException("识别码不是当前单据，请打开对应原单核对。");
        return null;
    }
}

// Identifiers only: a printed code never grants access, posts stock or confirms payment.
public sealed record InventoryPrintCode(int ShopId, string Kind, long Id, Guid? Line)
{
    private static readonly string[] Kinds = ["purchase", "receipt", "return", "stocktake", "transfer", "product"];
    public static string Encode(int shop, string kind, long id, Guid? line = null)
    {
        if (shop <= 0 || id <= 0 || !Kinds.Contains(kind) || line == Guid.Empty || line is not null && kind != "product")
            throw new ArgumentException("无效的店铺、单据或商品标识。");
        return FormattableString.Invariant($"jsh://inventory/v1/{shop}/{kind}/{id}") + (line is {} key ? $"?line={key:N}" : "");
    }
    public static InventoryPrintCode Parse(string value, int currentShop)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "jsh" || uri.Host != "inventory" || uri.Fragment.Length != 0)
            throw new FormatException("不是平台进销存识别码。");
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out var shop) || shop != currentShop ||
            !long.TryParse(parts[3], out var id)) throw new FormatException("识别码不属于本店或格式无效。");
        Guid? line = null;
        if (uri.Query.Length > 0)
        {
            if (!uri.Query.StartsWith("?line=", StringComparison.Ordinal) || !Guid.TryParseExact(uri.Query[6..], "N", out var key))
                throw new FormatException("批次识别码无效。");
            line = key;
        }
        if (Encode(shop, parts[2], id, line) != value) throw new FormatException("识别码格式无效。");
        return new(shop, parts[2], id, line);
    }
}

public static class InventoryPrintDocuments
{
    private static string Qty(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    private static string State(int status) => status == 1 ? "已过账" : "草稿 · 未过账";
    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static string Product(long id, IReadOnlyDictionary<long, string>? names) => names?.GetValueOrDefault(id) ?? $"商品 #{id}";
    public static InventoryPrintDocument Purchase(int shop, string name, ShopPurchaseOrder doc) => new(shop, name,
        "purchase", doc.Id, doc.OrderNumber, "采购单", doc.StatusLabel, doc.CreatedOnUtc,
        [$"供应商 {doc.SupplierName}", $"仓库 {doc.WarehouseName}", $"采购日期 {doc.OrderDate:yyyy-MM-dd}",
            $"预计到货 {doc.ExpectedDate:yyyy-MM-dd}", $"备注 {doc.Remark}"],
        doc.Lines.Select(x => new InventoryPrintRow(x.ProductName, $"商品 #{x.ProductId} · SKU {x.Sku} · 单位 {x.Unit} · 已收 {Qty(x.ReceivedQuantity)}", x.Quantity, x.UnitPrice, x.LineAmount)).ToArray(),
        doc.Lines.Select(x => new InventoryPrintLabel(x.LineKey.ToString("N"), x.ProductId, x.ProductName, x.Sku, x.Unit)).ToArray(),
        doc.Subtotal, doc.TaxAmount, doc.TotalAmount, doc.CurrencyCode);

    public static InventoryPrintDocument Receipt(int shop, string name, ShopGoodsReceipt doc, ShopPurchaseOrder order)
    {
        if (doc.PurchaseOrderId != order.Id) throw new ArgumentException("收货单与采购单不一致。");
        var lines = order.Lines.ToDictionary(x => x.Id);
        ShopPurchaseOrderLine Source(ShopGoodsReceiptLine x) => lines.TryGetValue(x.PurchaseOrderLineId, out var source) && source.ProductId == x.ProductId
            ? source : throw new ArgumentException("收货商品与原采购行不一致。");
        return new(shop, name, "receipt", doc.Id, doc.ReceiptNumber, "采购收货入库单", State(doc.Status), doc.ReceivedOnUtc,
            [$"采购单 {order.OrderNumber}", $"供应商 {order.SupplierName}", $"仓库 {order.WarehouseName}"],
            doc.Lines.Select(x => new InventoryPrintRow(Source(x).ProductName,
                $"商品 #{x.ProductId} · SKU {Source(x).Sku} · 单位 {Source(x).Unit}\n批次 {x.BatchNo ?? "—"} · 生产 {x.ProductionDate:yyyy-MM-dd} · 到期 {x.ExpiryDate:yyyy-MM-dd}", x.Quantity, x.UnitCost, x.LineAmount)).ToArray(),
            doc.Lines.Select(x => new InventoryPrintLabel(x.LineKey.ToString("N"), x.ProductId, Source(x).ProductName, Source(x).Sku, Source(x).Unit, x.BatchNo, x.ProductionDate, x.ExpiryDate, x.LineKey)).ToArray(),
            doc.Subtotal, doc.TaxAmount, doc.TotalAmount, order.CurrencyCode);
    }
    public static InventoryPrintDocument Return(int shop, string name, ShopPurchaseReturn doc, ShopGoodsReceipt receipt, ShopPurchaseOrder order)
    {
        if (doc.GoodsReceiptId != receipt.Id) throw new ArgumentException("退货单与原收货单不一致。");
        var source = Receipt(shop, name, receipt, order);
        var lines = receipt.Lines.ToDictionary(x => x.Id);
        InventoryPrintLabel Label(ShopPurchaseReturnLine x) => lines.TryGetValue(x.GoodsReceiptLineId, out var line) && line.ProductId == x.ProductId
            ? source.Labels.Single(y => y.ReceiptLine == line.LineKey) : throw new ArgumentException("退货商品与原收货行不一致。");
        return new(shop, name, "return", doc.Id, doc.ReturnNumber, "采购退货出库单", State(doc.Status), doc.ReturnedOnUtc,
            [$"原收货单 {receipt.ReceiptNumber}", $"供应商 {order.SupplierName}", $"仓库 {order.WarehouseName}"],
            doc.Lines.Select(x => new InventoryPrintRow(Label(x).Name, $"商品 #{x.ProductId} · 批次 {Label(x).BatchNo ?? "—"} · 原收货行 #{x.GoodsReceiptLineId}", x.Quantity, x.UnitCost, x.LineAmount)).ToArray(),
            doc.Lines.Select(Label).ToArray(), doc.Subtotal, doc.TaxAmount, doc.TotalAmount, order.CurrencyCode);
    }
    public static InventoryPrintDocument Stocktake(int shop, string name, ShopStocktakeDocument doc, string warehouse, IReadOnlyDictionary<long, string>? names = null) => new(shop, name,
        "stocktake", doc.Id, $"#{doc.Id}", "库存盘点单", State(doc.Status), Utc(doc.CreatedOnUtc), [$"仓库 {warehouse}"],
        doc.Lines.Select(x => new InventoryPrintRow(Product(x.ProductId, names), $"账面 {Qty(x.ExpectedQuantity)} · 实盘 {Qty(x.CountedQuantity)} · 差异 {Qty(x.Difference)}", x.CountedQuantity, null, null)).ToArray(),
        doc.Lines.Select(x => new InventoryPrintLabel(x.LineKey.ToString("N"), x.ProductId, Product(x.ProductId, names), null, null)).ToArray());
    public static InventoryPrintDocument Transfer(int shop, string name, ShopStockTransferDocument doc, string from, string to, IReadOnlyDictionary<long, string>? names = null) => new(shop, name,
        "transfer", doc.Id, $"#{doc.Id}", "仓库调拨单", State(doc.Status), Utc(doc.CreatedOnUtc), [$"调出仓 {from}", $"调入仓 {to}"],
        doc.Lines.Select(x => new InventoryPrintRow(Product(x.ProductId, names), $"商品 #{x.ProductId}", x.Quantity, x.UnitCost, x.Amount)).ToArray(),
        doc.Lines.Select(x => new InventoryPrintLabel(x.LineKey.ToString("N"), x.ProductId, Product(x.ProductId, names), null, null)).ToArray());
}
