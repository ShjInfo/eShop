using System.Net;
using System.Net.Sockets;
using System.Text;
using eShop.ClientApp.Services.Pos;
using eShop.Shop.API;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class InventoryPrintingTests
{
    public TestContext TestContext { get; set; } = null!;
    private static ShopPurchaseOrder Purchase => new(7, Guid.NewGuid(), "PO-0007", 3, "测试供应商", 2, "主仓",
        0, "草稿", "CNY", new(2026, 11, 28), null, 20, 2.6m, 22.6m, "打印测试，未入库", 1, DateTimeOffset.UtcNow, null,
        [new(10, Guid.NewGuid(), 5, "SKU-005", "保温杯 / 雾白500ml", "个", 2, 0, 11.3m, .13m, 2.6m, 0, 22.6m, null)]);
    private static ShopGoodsReceipt Receipt(ShopPurchaseOrder order) => new(8, Guid.NewGuid(), "GR-0008", order.Id, 3, 2, 1,
        DateTimeOffset.UtcNow, 20, 2.6m, 22.6m, Guid.NewGuid(), DateTimeOffset.UtcNow, 2, 3,
        [new(11, Guid.NewGuid(), 10, 5, 1, 10, .13m, 1.3m, 11.3m, "A批", new(2026, 11, 1), new(2027, 11, 1)),
         new(12, Guid.NewGuid(), 10, 5, 1, 10, .13m, 1.3m, 11.3m, "B批", new(2026, 11, 2), new(2027, 11, 2))], null);
    [TestMethod]
    public void PurchaseCarriesActualStatusQuantityMoneyAndOriginalSku()
    {
        var source = Purchase; var doc = InventoryPrintDocuments.Purchase(4, "测试店", source);
        Assert.AreEqual("草稿", doc.Status); Assert.AreEqual(22.6m, doc.Total);
        Assert.AreEqual(source.Lines[0].LineAmount, doc.Rows[0].Amount);
        Assert.AreEqual("SKU-005", doc.Labels[0].Sku); Assert.IsNull(doc.Labels[0].ReceiptLine);
    }
    [TestMethod]
    public void SameProductInTwoBatchesHasDifferentQrAndDates()
    {
        var order = Purchase; var doc = InventoryPrintDocuments.Receipt(4, "测试店", Receipt(order), order);
        Assert.AreEqual("已过账", doc.Status); Assert.HasCount(2, doc.Labels);
        Assert.AreNotEqual(doc.LabelQr(doc.Labels[0]), doc.LabelQr(doc.Labels[1]));
        Assert.AreEqual("A批", doc.Labels[0].BatchNo);
        Assert.AreEqual(new DateOnly(2027, 11, 2), doc.Labels[1].ExpiryDate);
        var qr = InventoryPrintCode.Parse(doc.LabelQr(doc.Labels[1]), 4);
        Assert.AreEqual(5L, qr.Id); Assert.AreEqual(doc.Labels[1].ReceiptLine, qr.Line);
    }
    [TestMethod]
    public void CrossShopForeignLinesAndMalformedCodesAreRejected()
    {
        var order = Purchase; var receipt = Receipt(order);
        Assert.ThrowsExactly<ArgumentException>(() => InventoryPrintDocuments.Receipt(4, "店", receipt with { PurchaseOrderId = 999 }, order));
        Assert.ThrowsExactly<ArgumentException>(() => InventoryPrintDocuments.Receipt(4, "店", receipt with { Lines = [receipt.Lines[0] with { ProductId = 999 }] }, order));
        Assert.ThrowsExactly<FormatException>(() => InventoryPrintCode.Parse(InventoryPrintCode.Encode(4, "receipt", 8), 5));
        Assert.ThrowsExactly<FormatException>(() => InventoryPrintCode.Parse("jsh://inventory/v1/4/receipt/8?post=true", 4));
        Assert.ThrowsExactly<ArgumentException>(() => InventoryPrintCode.Encode(4, "post", 8));
    }
    [TestMethod]
    [DataRow(58)]
    [DataRow(80)]
    public void LongTextAndControlsFitPaperAndLabelsDoNotLeakPurchaseCost(int width)
    {
        var order = Purchase with { Remark = "unsafe\u001b@\u202e" + new string('长', 100) };
        var doc = InventoryPrintDocuments.Purchase(4, new string('店', 80), order);
        var options = new PosHardwareOptions("Fake", "", width, "Fake", "GBK");
        var layout = InventoryPrintLayout.Create(doc, options);
        foreach (var line in layout.Elements.Where(x => x.Kind == PosReceiptElementKind.Text))
        { Assert.IsLessThanOrEqualTo(options.Columns, EscPosReceiptRenderer.DisplayWidth(line.Text, Encoding.GetEncoding("GBK"))); Assert.DoesNotContain('\u001b', line.Text); Assert.DoesNotContain('\u202e', line.Text); }
        var label = InventoryPrintLayout.Create(doc, options, doc.Labels[0].Key);
        Assert.IsFalse(label.Elements.Any(x => x.Text.Contains("11.3") || x.Text.Contains("22.6") || x.Text.Contains("供应商")));
        Assert.AreEqual(doc.LabelQr(doc.Labels[0]), label.Elements.Single(x => x.Kind == PosReceiptElementKind.Qr).Text);
        Assert.ThrowsExactly<FormatException>(() => InventoryPrintLayout.Create(doc, options, "missing"));
    }
    [TestMethod]
    public void ScanMatchesOnlyCurrentDocumentAndExactBatchWithoutPosting()
    {
        var order = Purchase;
        var document = InventoryPrintDocuments.Purchase(4, "测试店", order);
        Assert.AreEqual(document.Labels[0], document.MatchCode(document.LabelQr(document.Labels[0])));
        Assert.IsNull(document.MatchCode(document.Qr));
        Assert.ThrowsExactly<FormatException>(() => document.MatchCode(InventoryPrintCode.Encode(4, "purchase", order.Id + 1)));
        Assert.ThrowsExactly<FormatException>(() => document.MatchCode(InventoryPrintCode.Encode(5, "product", 5)));
        Assert.ThrowsExactly<FormatException>(() => document.MatchCode(InventoryPrintCode.Encode(4, "product", 999)));
        Assert.ThrowsExactly<FormatException>(() => document.MatchCode(null!));
        var batches = InventoryPrintDocuments.Receipt(4, "测试店", Receipt(order), order);
        Assert.AreEqual(batches.Labels[1], batches.MatchCode(batches.LabelQr(batches.Labels[1])));
        Assert.ThrowsExactly<FormatException>(() => batches.MatchCode(InventoryPrintCode.Encode(4, "product", 5)));
        Assert.ThrowsExactly<FormatException>(() => batches.MatchCode(InventoryPrintCode.Encode(4, "product", 5, Guid.NewGuid())));
    }
    [TestMethod]
    public void DraftCountAndTransferDoNotInventCostOrPostedStock()
    {
        var count = InventoryPrintDocuments.Stocktake(4, "店", new(1, Guid.NewGuid(), 2, 0, Guid.NewGuid(), DateTime.UtcNow, null,
            [new(Guid.NewGuid(), 5, 4, 3, -1, null, null)]), "主仓");
        Assert.AreEqual("草稿 · 未过账", count.Status); Assert.IsNull(count.Total); Assert.IsNull(count.Rows[0].Amount);
        var transfer = InventoryPrintDocuments.Transfer(4, "店", new(1, Guid.NewGuid(), 2, 3, 0, Guid.NewGuid(), DateTime.UtcNow, null,
            [new(Guid.NewGuid(), 5, 2, null, null, null, null)]), "主仓", "分仓");
        Assert.IsNull(transfer.Rows[0].Amount); Assert.IsNull(transfer.Rows[0].UnitPrice);
    }
    [TestMethod]
    public async Task InventoryRawPrintUsesSameTransportWithoutDrawerPulse()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var ct = TestContext.CancellationToken;
        var options = new PosHardwareOptions("Network", "隔离打印测试", 58, "Fake", "GBK", "127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        var document = InventoryPrintDocuments.Purchase(4, "测试店", Purchase);
        var renderer = new EscPosReceiptRenderer(options); var bytes = renderer.Render(InventoryPrintLayout.Create(document, options));
        var connection = listener.AcceptTcpClientAsync(ct);
        await new TcpPosPrinter(options, renderer).PrintRawAsync(bytes, ct);
        using var client = await connection; using var output = new MemoryStream(); await client.GetStream().CopyToAsync(output, ct);
        CollectionAssert.AreEqual(bytes, output.ToArray());
        Assert.IsFalse(bytes.AsSpan().IndexOf(EscPosReceiptRenderer.OpenCashDrawer()) >= 0);
    }
}
