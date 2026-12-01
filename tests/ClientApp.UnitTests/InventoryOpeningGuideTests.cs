using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace ClientApp.UnitTests;

[TestClass]
public class InventoryOpeningGuideTests
{
    [TestMethod]
    public void FinancialOpeningDateGuidesToMonthStartWithoutChangingTheDraftDate()
    {
        var selected=new DateOnly(2026,11,21);
        var issue=InventoryOpeningGuide.OpeningDateIssue(selected,true);
        Assert.IsNotNull(issue);
        Assert.Contains("2026-11-21",issue);Assert.Contains("2026-11-01",issue);
        Assert.AreEqual(21,selected.Day);
        Assert.IsNull(InventoryOpeningGuide.OpeningDateIssue(new(2026,11,1),true));
        Assert.IsNull(InventoryOpeningGuide.OpeningDateIssue(new(2026,2,1),true));
        Assert.IsNull(InventoryOpeningGuide.OpeningDateIssue(selected,false));
    }

    [TestMethod]
    public void FinancialDateFailureHasSpecificGuidanceInsteadOfVersionConflict()
    {
        var topic=new HelpService().ResolveFailure(new(HelpKeys.InventoryOpening,null,"Owner",40,1,null,HelpKeys.OpeningFinanceDate),409);
        Assert.IsNotNull(topic);
        Assert.AreNotEqual(HelpKeys.Conflict,topic.Key);
        Assert.Contains(HelpKeys.InventoryOpening,topic.RelatedKeys);
    }
    [TestMethod]
    public void ExistingBusinessOpeningFailureExplainsDuplicatePostingInsteadOfVersionConflict()
    {
        var topic=new HelpService().ResolveFailure(new(HelpKeys.InventoryOpening,null,"Owner",40,1,null,HelpKeys.OpeningExistingFinance),409);
        Assert.AreEqual(HelpKeys.OpeningExistingFinance,topic.Key);
        Assert.Contains("资金流水",topic.Summary);
        Assert.Contains(HelpKeys.InventoryOpening,topic.RelatedKeys);
        Assert.AreNotEqual(HelpKeys.Conflict,topic.Key);
    }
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
