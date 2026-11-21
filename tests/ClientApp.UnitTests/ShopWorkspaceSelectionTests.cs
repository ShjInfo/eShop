using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests;

[TestClass]
public class ShopWorkspaceSelectionTests
{
    private static readonly ShopDirectoryEntry Owned = new(1,"本店","","",true,IsStaff:true,Role:"Owner");
    private static readonly ShopDirectoryEntry Staff = new(2,"任职店","","",false,IsStaff:true,Role:"Cashier");

    [TestMethod]
    public void OwnerAutomaticallyUsesOnlyOwnedShopEvenWhenPreviouslyVisitingAnotherShop()
    {
        var result=ShopWorkspaceSelection.Resolve([Owned,Staff],previous:2);
        Assert.AreEqual(1,result.Selected!.Id);Assert.IsTrue(result.Locked);
    }
    [TestMethod]
    public void EnteredShopIsLockedAndDoesNotExposeOtherAuthorizedShops()
    {
        var entered=ShopWorkspaceSelection.Resolve([Owned,Staff],current:2);
        Assert.AreEqual(2,entered.Selected!.Id);Assert.IsTrue(entered.Locked);
        var explicitShop=ShopWorkspaceSelection.Resolve([Owned,Staff],requested:1,current:2);
        Assert.AreEqual(1,explicitShop.Selected!.Id);Assert.IsTrue(explicitShop.Locked);
    }
    [TestMethod]
    public void InvalidOrUnauthorizedExplicitShopNeverFallsBackToOwnedShop()
    {
        foreach(var id in new[]{0,999})
        {
            var result=ShopWorkspaceSelection.Resolve([Owned],requested:id);
            Assert.IsNull(result.Selected);Assert.IsTrue(result.Locked);Assert.IsFalse(string.IsNullOrEmpty(result.Message));
        }
    }
    [TestMethod]
    public void LegacyMultipleOwnershipRequiresRepairInsteadOfArbitrarilyChoosingAStore()
    {
        var result=ShopWorkspaceSelection.Resolve([Owned,Owned with {Id=3}]);
        Assert.IsNull(result.Selected);Assert.IsTrue(result.Locked);
        Assert.IsNull(ShopWorkspaceSelection.Resolve([Owned,Owned with {Id=3}],requested:1).Selected);
    }
    [TestMethod]
    public void SingleStaffShopNeedsNoPickerButUnscopedMultipleStaffAssignmentsCanStillBeChosen()
    {
        Assert.IsTrue(ShopWorkspaceSelection.Resolve([Staff]).Locked);
        Assert.IsFalse(ShopWorkspaceSelection.Resolve([Staff,Staff with {Id=3}]).Locked);
    }
}
