using eShop.ClientApp.ViewModels;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ShopPurchasingInteractionTests
{
    [TestMethod]
    public void FormRetryReusesKeyAndChangedInputOrNewDialogGetsAnotherKey()
    {
        var dialog = new ShopPurchasingAttempt();
        var first = dialog.KeyFor("item:1|quantity:4");
        Assert.AreEqual(first, dialog.KeyFor("item:1|quantity:4"));
        var changed = dialog.KeyFor("item:1|quantity:6");
        Assert.AreNotEqual(first, changed);
        Assert.AreEqual(changed, dialog.KeyFor("item:1|quantity:6"));
        Assert.AreNotEqual(changed, new ShopPurchasingAttempt().KeyFor("item:1|quantity:6"));
    }

    [TestMethod]
    [DataRow("Owner", true, true, true)]
    [DataRow("Purchaser", true, false, false)]
    [DataRow("Warehouse", false, true, false)]
    [DataRow("Accountant", false, false, false)]
    [DataRow("Viewer", false, false, false)]
    public void RoleGatesControlVisibility(string role, bool purchase, bool stock, bool approve)
    {
        Assert.AreEqual(purchase, ShopPurchasingAccess.CanPurchase(role));
        Assert.AreEqual(stock, ShopPurchasingAccess.CanHandleStock(role));
        Assert.AreEqual(approve, ShopPurchasingAccess.CanApprove(role));
        Assert.IsFalse(ShopPurchasingAccess.WritesEnabled(false, 0));
        Assert.IsFalse(ShopPurchasingAccess.WritesEnabled(true, 1));
        Assert.IsFalse(ShopPurchasingAccess.WritesEnabled(true, 2));
        Assert.IsTrue(ShopPurchasingAccess.WritesEnabled(true, 0));
    }

    [TestMethod]
    public void StaffNavigationIncludesOnlyThePurchasingWorkspaceSections()
    {
        var navigation = new AdminNavigationViewModel();
        navigation.ConfigureAccess(false, true, staffOnly: true);
        foreach (var section in new[] { "shop-purchases", "shop-payables", "shop-inventory-reports" })
            Assert.AreEqual($"ShopPurchasingWorkspace?section={section}", navigation.Select(section)?.Route);
        Assert.IsNull(navigation.Select("shop-suppliers"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ShopFinanceRoutesAreAvailableToShopOwnersAndStaff(bool staffOnly)
    {
        var navigation = new AdminNavigationViewModel();
        navigation.ConfigureAccess(false, true, staffOnly);
        Assert.AreEqual("ShopFinanceCashflow?section=shop-finance-cashflow", navigation.Select("shop-finance-cashflow")?.Route);
        Assert.AreEqual("ShopFinanceAnalysis?section=shop-finance-analysis", navigation.Select("shop-finance-analysis")?.Route);
        navigation.ConfigureAccess(false, false);
        Assert.IsNull(navigation.Select("shop-finance-cashflow"));
        Assert.IsNull(navigation.Select("shop-finance-analysis"));
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AccountingRoutesAreRegisteredForShopNavigation(bool staffOnly)
    {
        var routes = new Dictionary<string, string>
        {
            ["shop-finance-accounting"] = "ShopFinanceAccounting",
            ["shop-finance-vouchers"] = "ShopFinanceVouchers",
            ["shop-finance-reports"] = "ShopFinanceReports",
            ["shop-finance-close"] = "ShopFinancePeriodClose"
        };
        var navigation = new AdminNavigationViewModel();
        navigation.ConfigureAccess(false, true, staffOnly);
        foreach (var (section, route) in routes)
            Assert.AreEqual($"{route}?section={section}", navigation.Select(section)?.Route);

        navigation.ConfigureAccess(false, false);
        foreach (var section in routes.Keys)
            Assert.IsNull(navigation.Select(section));
    }

}

