using System.Text;
using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosHardwareTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly PosReceipt Receipt = new(
        "测试门店",
        "POS-0001",
        "1号收银台",
        "收银员甲",
        new DateTimeOffset(2026, 11, 11, 10, 30, 0, TimeSpan.FromHours(8)),
        [
            new("中文商品名称较长用于验证换行", 2, 12.3456m, 24.6912m),
            new("矿泉水", 1, 2m, 2m)
        ],
        26.6912m,
        1.6912m,
        1.50m,
        26.50m,
        [new(PosPaymentMethod.Cash, 30m, 3.50m)],
        3.50m,
        MemberCode: "M-001",
        PointsEarned: 26,
        PointsBalance: 126,
        CouponCode: "C-001");

    [TestMethod]
    public void EscPosContainsInitialiseChineseAndCut()
    {
        var bytes = new EscPosReceiptRenderer(PosHardwareOptions.Default).Render(Receipt);
        CollectionAssert.AreEqual(new byte[] { 0x1B, 0x40 }, bytes[..2]);
        CollectionAssert.AreEqual(new byte[] { 0x1D, 0x56, 0x00 }, bytes[^3..]);
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("测试门店", text);
        Assert.Contains("POS-0001", text);
        Assert.Contains("中文商品名称较长用于验证换行", text);
        Assert.Contains("***001", text);
        Assert.DoesNotContain("M-001",text);
        Assert.Contains("C-001", text);
    }

    [TestMethod]
    public void ReceiptHasMoneyTotalsAndChange()
    {
        var text = Encoding.UTF8.GetString(new EscPosReceiptRenderer(PosHardwareOptions.Default).Render(Receipt));
        Assert.Contains("小计", text);
        Assert.Contains("优惠", text);
        Assert.Contains("税额", text);
        Assert.Contains("合计", text);
        Assert.Contains("找零", text);
        Assert.Contains("3.50", text);
    }

    [TestMethod]
    public void ElectronicReceiptPrintsItsPublicUrlInQrWithoutReplacingOrderClaim()
    {
        const string url = "https://shop.example.test/api/shop/r#0123456789abcdef";
        var renderer = new EscPosReceiptRenderer(PosHardwareOptions.Default);
        var bytes = renderer.Render(Receipt with { ElectronicReceiptUrl = url, ClaimCode = "CLAIM-123" });
        var code = Encoding.ASCII.GetBytes(url);
        var offset = bytes.AsSpan().IndexOf(code);
        Assert.IsGreaterThanOrEqualTo(8, offset);
        CollectionAssert.AreEqual(new byte[] { 0x1D, 0x28, 0x6B, (byte)(code.Length + 3), 0, 49, 80, 48 },
            bytes[(offset - 8)..offset]);
        CollectionAssert.AreEqual(new byte[] { 0x1D, 0x28, 0x6B, 3, 0, 49, 81, 48 },
            bytes[(offset + code.Length)..(offset + code.Length + 8)]);
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("CLAIM-123", text);
        Assert.Contains("电子小票", text);
    }

    [TestMethod]
    public void DrawerPulseIsStandardEscPos()
    {
        CollectionAssert.AreEqual(new byte[] { 0x1B, 0x70, 0x00, 0x19, 0xFA }, EscPosReceiptRenderer.OpenCashDrawer());
    }

    [TestMethod]
    public async Task FakePrinterRecordsBytesAndDrawerReason()
    {
        var drawer = new FakeCashDrawer();
        var printer = new FakeReceiptPrinter(new EscPosReceiptRenderer(PosHardwareOptions.Default), drawer);
        await printer.PrintAsync(Receipt, TestContext.CancellationToken);
        await printer.OpenDrawerAsync(CashDrawerReason.CashSale, TestContext.CancellationToken);
        Assert.HasCount(1, printer.Prints);
        CollectionAssert.AreEqual(new byte[] { 0x1B, 0x40 }, printer.Prints[0][..2]);
        CollectionAssert.AreEqual(new[] { CashDrawerReason.CashSale }, printer.DrawerReasons);
        CollectionAssert.AreEqual(new[] { CashDrawerReason.CashSale }, drawer.Opens);
    }

    [TestMethod]
    public void BarcodeNormalizerTrimsScannerLineEndings()
    {
        Assert.AreEqual("6901234567890", PosBarcode.Normalize(" 6901234567890\r\n"));
        Assert.ThrowsExactly<FormatException>(() => PosBarcode.Normalize(" "));
        Assert.ThrowsExactly<FormatException>(() => PosBarcode.Normalize("ABC\u0001"));
    }

    [TestMethod]
    public void OptionsRejectUnsupportedPaperOrAdapter()
    {
        new PosHardwareOptions("EscPos", "", 58, "Fake").Validate();
        new PosHardwareOptions("Fake", "", 80, "Fake").Validate();
        Assert.ThrowsExactly<ArgumentException>(() => new PosHardwareOptions("Bogus", "", 80, "Fake").Validate());
        Assert.ThrowsExactly<ArgumentException>(() => new PosHardwareOptions("EscPos", "", 57, "Fake").Validate());
        Assert.ThrowsExactly<ArgumentException>(() => new PosHardwareOptions("99", "", 80, "Fake").Validate());
        Assert.ThrowsExactly<ArgumentException>(() => new PosHardwareOptions("Fake", "", 80, "99").Validate());
    }

    [TestMethod]
    public void LegacyChineseEncodingProducesExpectedPrinterBytes()
    {
        var options=new PosHardwareOptions("Fake","",58,"Fake","GBK");
        var receipt=PosHardwareTestReceipt.Create("中文","测试终端",DateTimeOffset.UtcNow);
        var bytes=new EscPosReceiptRenderer(options).Render(receipt);
        Assert.IsTrue(bytes.AsSpan().IndexOf(new byte[]{0xD6,0xD0,0xCE,0xC4})>=0);
        Assert.IsFalse(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("中文"))>=0);
    }

    [TestMethod]
    public async Task DeviceTestReceiptHasNoPaymentOrCustomerClaim()
    {
        var receipt=PosHardwareTestReceipt.Create("测试门店","测试终端",DateTimeOffset.UtcNow);
        Assert.Contains("非交易",receipt.OrderNumber);Assert.AreEqual(0m,receipt.Total);
        Assert.IsEmpty(receipt.Payments);Assert.IsNull(receipt.ClaimCode);Assert.IsNull(receipt.MemberCode);
        Assert.AreEqual(0L,receipt.ShiftId);
        var printer=new FakeReceiptPrinter(new EscPosReceiptRenderer(PosHardwareOptions.Default));
        await printer.PrintAsync(receipt,TestContext.CancellationToken);
        Assert.HasCount(1,printer.Prints);Assert.IsEmpty(printer.DrawerReasons);
    }

    [TestMethod]
    public void PaymentStateOnlyAllowsForwardTransitions()
    {
        Assert.AreEqual(PosPaymentStatus.Paid, PosPaymentTransitions.Apply(PosPaymentStatus.Pending, PosPaymentStatus.Paid));
        Assert.AreEqual(PosPaymentStatus.PartiallyRefunded,
            PosPaymentTransitions.Apply(PosPaymentStatus.Paid, PosPaymentStatus.PartiallyRefunded));
        Assert.AreEqual(PosPaymentStatus.Refunded,
            PosPaymentTransitions.Apply(PosPaymentStatus.PartiallyRefunded, PosPaymentStatus.Refunded));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            PosPaymentTransitions.Apply(PosPaymentStatus.Refunded, PosPaymentStatus.Paid));
    }

    [TestMethod]
    public void FakeBarcodeScannerFeedsNormalizedValues()
    {
        var scanner = new FakeBarcodeScanner();
        scanner.Feed(" 12345\r\n");
        Assert.AreEqual("12345", scanner.Next());
        Assert.ThrowsExactly<InvalidOperationException>(() => scanner.Next());
    }
}
