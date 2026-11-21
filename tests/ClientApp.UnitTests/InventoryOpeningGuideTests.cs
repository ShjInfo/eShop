using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace ClientApp.UnitTests;

[TestClass]
public class InventoryOpeningGuideTests
{
    private static readonly ShopCapabilitiesDto Owner = new(1, 40, 1, false, false, "Owner");
    private static readonly ShopOpeningResult Preview = new(true, 1, 0, 0, 0, 0, 0, 10, 100, 0, []);

    [TestMethod]
    public void ApplyingRequiresOwnerOpeningModeValidPreviewAndExplicitAcknowledgement()
    {
        Assert.IsTrue(InventoryOpeningGuide.CanApply(Owner, Preview, true));
        Assert.IsFalse(InventoryOpeningGuide.CanApply(Owner, Preview, false));
        Assert.IsFalse(InventoryOpeningGuide.CanApply(Owner with { Role="Cashier" }, Preview, true));
        Assert.IsFalse(InventoryOpeningGuide.CanApply(Owner with { WriteMode=0 }, Preview, true));
        Assert.IsFalse(InventoryOpeningGuide.CanApply(Owner with { InventoryEnabled=true }, Preview, true));
        Assert.IsFalse(InventoryOpeningGuide.CanApply(Owner, Preview with { UnreviewedOrderCount=1 }, true));
        Assert.IsFalse(InventoryOpeningGuide.CanApply(Owner, Preview with { DryRun=false }, true));
        Assert.IsFalse(InventoryOpeningGuide.CanApply(Owner, null, true));
    }

    [TestMethod]
    public void InventoryOpeningHasItsOwnGuidanceDistinctFromAccountingBalances()
    {
        var topic = HelpCatalog.Find(HelpKeys.InventoryOpening)!;
        Assert.AreNotEqual(HelpKeys.Opening, topic.Key);
        Assert.Contains(HelpKeys.InventoryNotEnabled, topic.RelatedKeys);
        Assert.AreEqual(7, InventoryOpeningGuide.Steps.Length);
        Assert.IsTrue(InventoryOpeningGuide.Steps.Any(step=>step.Contains("试算")));
        Assert.IsTrue(InventoryOpeningGuide.Steps.Any(step=>step.Contains("恢复正常营业")));
    }
}
