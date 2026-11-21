using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace ClientApp.UnitTests;

[TestClass]
public class ShopOpeningAccessTests
{
    private static readonly ShopCapabilitiesDto Draft=new(1,40,0,false,false,"Owner");
    [TestMethod]
    public void DraftAllowsPreparationButLocksTransactionsAndPreservesHistory()
    {
        Assert.IsFalse(ShopOpeningAccess.Menu("shop-products",Draft).Restricted);
        Assert.IsFalse(ShopOpeningAccess.Menu("shop-coupons",Draft).Restricted);
        var pos=ShopOpeningAccess.Menu("shop-pos",Draft);
        Assert.IsTrue(pos.Restricted);Assert.IsFalse(pos.CanRead);
        foreach(var key in new[]{"shop-orders","shop-returns","shop-purchases","shop-finance-inventory","shop-payables"})
        {var gate=ShopOpeningAccess.Menu(key,Draft);Assert.IsTrue(gate.Restricted);Assert.IsTrue(gate.CanRead);}
    }
    [TestMethod]
    public void FinalReviewFreezesProductChangesAndEnabledNormalShopUnlocksBusiness()
    {
        Assert.IsTrue(ShopOpeningAccess.Menu("shop-products",Draft with {WriteMode=1}).Restricted);
        Assert.IsTrue(ShopOpeningAccess.Menu("shop-pos",Draft with {InventoryEnabled=true,WriteMode=1}).Restricted);
        Assert.IsFalse(ShopOpeningAccess.Menu("shop-pos",Draft with {InventoryEnabled=true}).Restricted);
        Assert.IsTrue(ShopOpeningAccess.Menu("shop-pos",null!).Restricted);
    }
    [TestMethod]
    public void NavigationLocksAreRefreshedWithoutRemovingHistoryOrBasicMenus()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(false,true);
        vm.ConfigureOpeningAccess(Draft);
        Assert.IsTrue(vm.Select("shop-orders")!.IsOpeningRestricted);
        Assert.IsFalse(vm.Select("shop-products")!.IsOpeningRestricted);
        Assert.StartsWith("🔒",vm.Select("shop-orders")!.DisplayTitle);
        vm.ConfigureOpeningAccess(Draft with {InventoryEnabled=true});
        Assert.IsFalse(vm.Select("shop-orders")!.IsOpeningRestricted);
        Assert.DoesNotContain("🔒",vm.Select("shop-orders")!.DisplayTitle);
    }
}
