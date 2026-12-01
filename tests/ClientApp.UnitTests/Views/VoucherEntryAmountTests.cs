using eShop.ClientApp.Views;

namespace ClientApp.UnitTests.Views;

[TestClass]
public class VoucherEntryAmountTests
{
    [TestMethod]
    [DataRow(0, "零元整")]
    [DataRow(10, "壹拾元整")]
    [DataRow(100000, "壹拾万元整")]
    [DataRow(1001, "壹仟零壹元整")]
    [DataRow(1010, "壹仟零壹拾元整")]
    [DataRow(1234.56, "壹仟贰佰叁拾肆元伍角陆分")]
    [DataRow(100.05, "壹佰元零伍分")]
    [DataRow(0.05, "伍分")]
    [DataRow(0.5, "伍角")]
    [DataRow(1000000, "壹佰万元整")]
    [DataRow(100000000, "壹亿元整")]
    [DataRow(100000001, "壹亿零壹元整")]
    [DataRow(100010001, "壹亿零壹万零壹元整")]
    [DataRow(100100001, "壹亿零壹拾万零壹元整")]
    [DataRow(123456789.12, "壹亿贰仟叁佰肆拾伍万陆仟柒佰捌拾玖元壹角贰分")]
    public void UppercaseFollowsAccountingReading(double value, string expected) =>
        Assert.AreEqual(expected, VoucherEntryAmount.Uppercase((decimal)value));

    [TestMethod]
    public void ManualVoucherAmountsAreLimitedToTwoDecimals()
    {
        Assert.IsTrue(VoucherEntryAmount.TryParse("12.34", out var amount));
        Assert.AreEqual(12.34m, amount);
        Assert.IsTrue(VoucherEntryAmount.TryParse("12.340", out amount));
        Assert.AreEqual(12.34m, amount);
        Assert.IsFalse(VoucherEntryAmount.TryParse("12.345", out _));
        Assert.IsFalse(VoucherEntryAmount.TryParse("0.0001", out _));
        Assert.IsNull(VoucherEntryAmount.Uppercase(12.3456m));
    }

    [TestMethod]
    public void ParsingAcceptsThousandsAndRejectsInvalidAmounts()
    {
        Assert.IsTrue(VoucherEntryAmount.TryParse("1,234.56", out var amount));
        Assert.AreEqual(1234.56m, amount);
        Assert.IsTrue(VoucherEntryAmount.TryParse("", out amount));
        Assert.AreEqual(0m, amount);
        Assert.IsFalse(VoucherEntryAmount.TryParse("-1", out _));
        Assert.IsFalse(VoucherEntryAmount.TryParse("abc", out _));
    }

    [TestMethod]
    public void FormatAndTotalAlwaysShowYuanJiaoFen()
    {
        Assert.AreEqual("", VoucherEntryAmount.Format(0));
        Assert.AreEqual("120.00", VoucherEntryAmount.Format(120));
        Assert.AreEqual("12.30", VoucherEntryAmount.Format(12.3m));
        Assert.AreEqual("860.00", VoucherEntryAmount.Total(860));
        Assert.AreEqual("0.00", VoucherEntryAmount.Total(0));
    }
}
