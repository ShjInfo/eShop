using System.Text;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class ShopVoucherListFilterTests
{
    [TestMethod]
    public void VoucherQueryEscapesTextAndFormatsAmountsWithoutLocale()
    {
        var filter = ShopVoucherListFilter.Parse(" a&%中 ", "1001", "12.3450", null!);
        Assert.AreEqual("&keyword=a%26%25%E4%B8%AD&accountCode=1001&minAmount=12.345", filter.QuerySuffix);
        Assert.AreEqual("", ShopVoucherListFilter.Parse(" ", "", "", "").QuerySuffix);
        Assert.ThrowsExactly<FormatException>(() => ShopVoucherListFilter.Parse("", "", "1.00000", ""));
        Assert.ThrowsExactly<FormatException>(() => ShopVoucherListFilter.Parse("", "", "2", "1"));
    }

    [TestMethod]
    public void VoucherSelectionCsvWritesOnlySelectionWithBomAndEscaping()
    {
        var key = Guid.Parse("d4ea217e-22ca-47cb-8f25-d01eea7103ef");
        var item = new ShopVoucherHeader(1, key, null, "2026-12-01", 1, "Manual", Guid.Empty, 0,
            10.12m, 10.12m, false, null, null, null, "筛选样本,\"凭证\"\r\n第二行");
        using var file = ShopVoucherSelectionCsv.Create([item], _ => "手工凭证", _ => "草稿");
        var bytes = file.ToArray();
        CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var csv = Encoding.UTF8.GetString(bytes[3..]);
        StringAssert.Contains(csv, $"\r\n手工草稿,2026-12-01,手工凭证,\"筛选样本,\"\"凭证\"\"\r\n第二行\",10.1200,10.1200,草稿,,{key:D}\r\n");
        using var spreadsheet = ShopVoucherSelectionCsv.Create([item with { Memo = "=1+1" }], _ => "手工凭证", _ => "草稿");
        StringAssert.Contains(Encoding.UTF8.GetString(spreadsheet.ToArray()), ",'=1+1,");
        if (Environment.GetEnvironmentVariable("ESHOP_PACK_A_EVIDENCE") is { Length: > 0 } evidence)
            File.WriteAllBytes(Path.Combine(evidence, "vouchers-selection.csv"), bytes);
    }
}
