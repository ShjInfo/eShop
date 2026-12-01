using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class ShopPaymentEntryCodeTests
{
    [TestMethod]
    public void PublicShopLocatorRoundTripsWithoutPaymentOrCustomerData()
    {
        Assert.IsTrue(ShopPaymentEntryCode.TryRead(ShopPaymentEntryCode.Create(123),out var id));
        Assert.AreEqual(123,id);
        Assert.Throws<ArgumentOutOfRangeException>(()=>ShopPaymentEntryCode.Create(0));
    }
    [TestMethod]
    [DataRow("https://qr.alipay.com/example")]
    [DataRow("https://evil.test/?shopId=1")]
    [DataRow("JSH-SHOP-PAY:2:1")]
    [DataRow("JSH-SHOP-PAY:1:0")]
    [DataRow("JSH-SHOP-PAY:1:01")]
    [DataRow("JSH-SHOP-PAY:1:-1")]
    [DataRow("JSH-SHOP-PAY:1:2147483648")]
    [DataRow("JSH-SHOP-PAY:1:1?amount=1")]
    [DataRow("M-0123456789ABCDEF0123456789ABCD")]
    public void ForeignOrMalformedCodesCannotChooseAPaymentShop(string code)
        =>Assert.IsFalse(ShopPaymentEntryCode.TryRead(code,out _));
}
