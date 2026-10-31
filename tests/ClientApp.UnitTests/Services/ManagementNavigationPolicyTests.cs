using eShop.ClientApp.Services.Navigation;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class ManagementNavigationPolicyTests
{
    [TestMethod]
    public void PlatformAdministratorGetsMaintenanceTab() =>
        Assert.AreEqual(ManagementTab.Maintenance, ManagementNavigationPolicy.GetTab(["PlatformAdministrators"]));

    [TestMethod]
    public void ShopAdministratorGetsOperationsTab() =>
        Assert.AreEqual(ManagementTab.Operations, ManagementNavigationPolicy.GetTab(["ShopAdministrators"]));

    [TestMethod]
    public void ShopAdminClaimGetsOperationsTab() =>
        Assert.AreEqual(ManagementTab.Operations, ManagementNavigationPolicy.GetTab(["shop_admin"]));

    [TestMethod]
    public void RegularCustomerGetsNoManagementTab() =>
        Assert.AreEqual(ManagementTab.None, ManagementNavigationPolicy.GetTab(["Registered"]));

    [TestMethod]
    public void PlatformAdministratorTakesPrecedence() =>
        Assert.AreEqual(ManagementTab.Maintenance, ManagementNavigationPolicy.GetTab(["ShopAdministrators", "PlatformAdministrators"]));
}
