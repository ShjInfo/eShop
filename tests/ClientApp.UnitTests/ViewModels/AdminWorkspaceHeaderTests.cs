namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class AdminWorkspaceHeaderTests
{
    [TestMethod]
    public void PlatformSpecificMaintenanceMenusDoNotUseTheShopIdentityHeader()
    {
        var navigation=new AdminNavigationViewModel();
        navigation.ConfigureAccess(true,false);
        Assert.IsTrue(navigation.VisibleItems.Any(item=>item.Key=="shop-categories"));
        // Checkout is a shared editor whose owner page selects the platform/shop context.
        foreach(var item in navigation.VisibleItems.Where(item=>item.Key!="checkout"))
            Assert.IsFalse(AdminNavigationViewModel.IsShopWorkspaceSection(item.Key),item.Key);
    }

    [TestMethod]
    public void ShopAndPlatformCategoriesRemainDistinctForAnAdministratorWithBothRoles()
    {
        var navigation=new AdminNavigationViewModel();
        navigation.ConfigureAccess(true,true);
        Assert.IsNotNull(navigation.Select("shop-categories"));
        Assert.IsNotNull(navigation.Select("shop-product-categories"));
        Assert.IsFalse(AdminNavigationViewModel.IsShopWorkspaceSection("shop-categories"));
        foreach(var key in new[]{"shop-product-categories","shop-backups","shop-opening-management","my-shops","checkout"})
        {
            Assert.IsTrue(AdminNavigationViewModel.IsShopWorkspaceSection(key),key);
            Assert.IsFalse(AdminNavigationViewModel.IsShopWorkspaceSection(key,platformMaintenance:true),key);
        }
    }
}
