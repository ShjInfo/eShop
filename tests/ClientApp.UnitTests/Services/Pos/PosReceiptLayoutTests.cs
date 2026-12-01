using System.Globalization;
using System.Text;
using System.Text.Json;
using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosReceiptLayoutTests
{
    public TestContext TestContext{get;set;}=null!;
    private static PosReceipt Sample=>PosHardwareTestReceipt.DesignSample("山海经信息","手机收银01",new(2026,11,28,2,30,0,TimeSpan.Zero));

    [TestMethod]
    [DataRow(58)]
    [DataRow(80)]
    public void LongShopProductAndReferenceFitTheSelectedPaper(int paper)
    {
        var receipt=Sample with{StoreName=new string('店',80),OrderNumber=new string('A',140),ShopAddress=new string('路',100),
            Lines=[new(new string('杯',80)+" / 500ml",1,199m,199m)],Payments=[new(PosPaymentMethod.AggregateQr,199m,Reference:new string('9',140))]};
        var options=new PosHardwareOptions("Fake","",paper,"Fake");var layout=PosReceiptPrintLayout.Create(receipt,options);
        Assert.IsTrue(layout.Elements.Where(x=>x.Kind==PosReceiptElementKind.Text).All(x=>EscPosReceiptRenderer.DisplayWidth(x.Text)*(x.DoubleWidth?2:1)<=options.Columns));
        Assert.IsTrue(layout.Elements.Any(x=>x.DoubleHeight&&x.Bold));
        Assert.AreEqual(new string('9',140),string.Concat(layout.Elements.Where(x=>x.Text.StartsWith("付款参考号 ",StringComparison.Ordinal)||(x.Text.Length>0&&x.Text.All(c=>c=='9'))).Select(x=>x.Text.Replace("付款参考号 ","").Trim())));
    }

    [TestMethod]
    public void PrintsBeijingTimeAndInvariantMoneyAndMasksMemberNumber()
    {
        var previous=CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
            var layout=PosReceiptPrintLayout.Create(Sample with{MemberCode="MEMBER123456"},PosHardwareOptions.Default);
            var text=string.Join('\n',layout.Elements.Select(x=>x.Text));
            Assert.Contains("2026-11-28 10:30:00",text);Assert.DoesNotContain("UTC",text);
            Assert.Contains("￥24.90",text);Assert.DoesNotContain("24,90",text);
            Assert.Contains("***456",text);Assert.DoesNotContain("MEMBER123456",text);
            Assert.IsFalse(layout.Elements.Any(x=>x.LeftText=="税额"));
        }
        finally{CultureInfo.CurrentCulture=previous;}
    }

    [TestMethod]
    public void UserTextCannotInjectPrinterCommands()
    {
        var layout=PosReceiptPrintLayout.Create(Sample with{StoreName="店\u001b@\u001dp\u0000\u202e",Lines=[new("商品\t\u001dV\n换行",1,0,0)]},PosHardwareOptions.Default);
        Assert.IsTrue(layout.Elements.All(x=>x.Text.All(c=>!char.IsControl(c)&&CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.Format)));
    }

    [TestMethod]
    public void GbkAmbiguousSymbolsAndRmbStillFitAndEncodeWithoutQuestionMarks()
    {
        var options=new PosHardwareOptions("Fake","",58,"Fake","GBK");
        var layout=PosReceiptPrintLayout.Create(Sample with{StoreName=new string('·',40)},options);
        var encoding=Encoding.GetEncoding("GBK");
        Assert.IsTrue(layout.Elements.Where(x=>x.Kind==PosReceiptElementKind.Text).All(x=>EscPosReceiptRenderer.DisplayWidth(x.Text,encoding)*(x.DoubleWidth?2:1)<=32));
        var text=encoding.GetString(new EscPosReceiptRenderer(options).Render(Sample));
        Assert.Contains("￥24.90",text);Assert.DoesNotContain("?24.90",text);
    }

    [TestMethod]
    public void DistinctClaimsAndElectronicReceiptsHaveSizedQrAndNoPaymentLabel()
    {
        var receipt=Sample with{ClaimCode="CLAIM-123",ElectronicReceiptUrl="https://example.test/r#"+new string('a',200)};
        foreach(var width in new[]{58,80})
        {
            var layout=PosReceiptPrintLayout.Create(receipt,new("Fake","",width,"Fake"));
            var qr=layout.Elements.Where(x=>x.Kind==PosReceiptElementKind.Qr).ToArray();Assert.HasCount(2,qr);
            Assert.AreEqual(receipt.ClaimCode,qr[0].Text);Assert.AreEqual(receipt.ElectronicReceiptUrl,qr[1].Text);
            foreach(var code in qr){using var generator=new QRCoder.QRCodeGenerator();using var data=generator.CreateQrCode(code.Text,QRCoder.QRCodeGenerator.ECCLevel.M);Assert.IsTrue(data.ModuleMatrix.Count*code.QrModuleSize<=(width==58?384:576));}
            Assert.IsTrue(layout.Elements.Any(x=>x.Text.Contains("不是付款码")));
        }
    }

    [TestMethod]
    public void NonTransactionAndRefundedReceiptsRemainExplicit()
    {
        var options=PosHardwareOptions.Default;
        var device=PosReceiptPrintLayout.Create(PosHardwareTestReceipt.Create("店","终端",DateTimeOffset.UtcNow),options);
        Assert.IsTrue(device.Elements.Any(x=>x.Text.Contains("非交易")&&x.Bold));
        var refunded=PosReceiptPrintLayout.Create(Sample with{Kind=PosReceiptKind.SimulatedSale,RefundedAmount=5m},options);
        Assert.IsTrue(refunded.Elements.Any(x=>x.Text.Contains("未扣真钱")));
        Assert.IsTrue(refunded.Elements.Any(x=>x.LeftText=="累计退款"&&x.RightText=="5.00"));
        var bytes=new EscPosReceiptRenderer(options).Render(Sample);
        CollectionAssert.AreEqual(new byte[]{0x1b,0x64,3,0x1d,0x56,0},bytes[^6..]);
    }

    [TestMethod]
    public void ExportVerifiedDesignLayouts()
    {
        var directory=Environment.GetEnvironmentVariable("ESHOP_RECEIPT_DESIGN_OUTPUT")??Path.Combine(TestContext.TestResultsDirectory!,"receipt-design");Directory.CreateDirectory(directory);
        foreach(var width in new[]{58,80})
        {
            var options=new PosHardwareOptions("Fake","",width,"Fake","GBK");
            var layout=PosReceiptPrintLayout.Create(Sample,options);
            var path=Path.Combine(directory,$"receipt-{width}.json");File.WriteAllText(path,JsonSerializer.Serialize(layout));TestContext.AddResultFile(path);
            File.WriteAllBytes(Path.Combine(directory,$"receipt-{width}.bin"),new EscPosReceiptRenderer(options).Render(Sample));
            var qrIndex=0;
            foreach(var code in layout.Elements.Where(x=>x.Kind==PosReceiptElementKind.Qr))
                File.WriteAllBytes(Path.Combine(directory,$"receipt-{width}-qr-{qrIndex++}.png"),QRCoder.PngByteQRCodeHelper.GetQRCode(code.Text,QRCoder.QRCodeGenerator.ECCLevel.M,code.QrModuleSize));
        }
    }
}
