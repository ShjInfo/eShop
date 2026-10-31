using eShop.ClientApp.Services.Theme;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class CurrencyAppearanceTests
{
    [TestMethod]
    [DataRow(null, "¥")]
    [DataRow("CNY", "¥")]
    [DataRow("USD", "$")]
    [DataRow("EUR", "€")]
    [DataRow("JPY", "¥")]
    [DataRow("unknown", "¥")]
    public void GetSymbolReturnsExpectedCurrencySymbol(string? code, string expected)
    {
        Assert.AreEqual(expected, CurrencyAppearance.GetSymbol(code));
    }
}
