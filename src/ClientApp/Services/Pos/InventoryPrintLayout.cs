using System.Globalization;
using System.Text;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Pos;

public static class InventoryPrintLayout
{
    public static PosReceiptPrintLayout Create(InventoryPrintDocument doc, PosHardwareOptions options, string labelKey = null)
    {
        options.Validate();
        _ = doc.Qr; // Validate identifiers before building output.
        var rows = new List<PosReceiptPrintElement>();
        var encoding = Encoding.GetEncoding(options.EncodingName);
        void Text(string value, bool bold = false, bool center = false)
        {
            var clean = new string((value ?? "").Where(c => c == '\n' || !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
            foreach (var line in EscPosReceiptRenderer.Wrap(clean, options.Columns, encoding))
                rows.Add(new(line, Alignment: center ? PosReceiptAlignment.Center : PosReceiptAlignment.Left, Bold: bold));
        }
        void Rule() => Text(new string('-', options.Columns));
        string Num(decimal number) => number.ToString("0.####", CultureInfo.InvariantCulture);
        void Qr(string value)
        {
            using var data = new QRCoder.QRCodeGenerator().CreateQrCode(value, QRCoder.QRCodeGenerator.ECCLevel.M);
            var module = Math.Min(5, ((options.PaperWidth == 58 ? 384 : 576) - 16) / data.ModuleMatrix.Count);
            if (module < 2) throw new FormatException("识别码无法适配所选纸宽。");
            rows.Add(new(value, PosReceiptElementKind.Qr, PosReceiptAlignment.Center, QrModuleSize: module));
        }
        Text(doc.ShopName, true, true);
        if (labelKey is not null)
        {
            var label = doc.Labels.SingleOrDefault(x => x.Key == labelKey) ?? throw new FormatException("标签行已变化，请重新选择。");
            Text(label.ReceiptLine is null ? "商品识别标签" : "商品批次标签", true, true); Rule();
            Text(label.Name, true); Text($"商品 #{label.ProductId}");
            if (!string.IsNullOrWhiteSpace(label.Sku)) Text("SKU " + label.Sku);
            if (!string.IsNullOrWhiteSpace(label.Unit)) Text("单位 " + label.Unit);
            if (!string.IsNullOrWhiteSpace(label.BatchNo)) Text("批次 " + label.BatchNo);
            if (label.ProductionDate is {} production) Text($"生产 {production:yyyy-MM-dd}");
            if (label.ExpiryDate is {} expiry) Text($"到期 {expiry:yyyy-MM-dd}");
            Qr(doc.LabelQr(label));
            Text("仅识别商品/批次，不代表库存数量", center: true);
        }
        else
        {
            Text(doc.Title, true, true); Text(doc.Status, true, true); Rule();
            Text("单号 " + doc.Number);
            Text("日期 " + doc.OccurredOnUtc.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            foreach (var fact in doc.Facts) Text(fact);
            Rule();
            foreach (var line in doc.Rows)
            {
                Text(line.Name, true); Text(line.Detail);
                Text("数量 " + Num(line.Quantity) + (line.UnitPrice is {} price ? " · 单价 " + Num(price) : ""));
                if (line.Amount is {} amount) Text("金额 " + amount.ToString("0.00", CultureInfo.InvariantCulture));
                Rule();
            }
            Text($"共 {doc.Rows.Count} 项");
            if (doc.Subtotal is {} subtotal) Text("未税 " + subtotal.ToString("0.00", CultureInfo.InvariantCulture));
            if (doc.Tax is {} tax) Text("税额 " + tax.ToString("0.00", CultureInfo.InvariantCulture));
            if (doc.Total is {} total) Text("合计 " + total.ToString("0.00", CultureInfo.InvariantCulture) + " " + doc.Currency, true);
            Qr(doc.Qr); Text("单据识别码 · 非付款码", center: true);
        }
        Text("打印不办理过账，请以系统状态为准", center: true);
        return new(options.PaperWidth, options.Columns, rows, options.EncodingName);
    }
}
