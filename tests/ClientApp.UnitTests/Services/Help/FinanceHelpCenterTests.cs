using eShop.ClientApp.Services.Help;
using eShop.ClientApp.ViewModels;

namespace ClientApp.UnitTests.Services.Help;

[TestClass]
public sealed class FinanceHelpCenterTests
{
    private readonly HelpService _service = new();
    private static readonly HelpContext Owner = new(HelpKeys.Accounting, null, HelpRoles.Owner, 15, 0, 0, null);

    [TestMethod]
    public void GlossarySearchMatchesChineseKeywordsAndCategory()
    {
        Assert.HasCount(25, _service.Search(Owner, HelpCategory.Glossary, null));
        Assert.AreEqual(HelpKeys.TermReopen, _service.Search(Owner, HelpCategory.Glossary, "反结账").Single().Key);
        Assert.AreEqual(HelpKeys.TermTrial, _service.Search(Owner, HelpCategory.Glossary, "试算 借贷").Single().Key);
        Assert.IsEmpty(_service.Search(Owner, HelpCategory.Pages, "反结账"));
    }

    [TestMethod]
    [DataRow(HelpRoles.Owner, 3)]
    [DataRow(HelpRoles.Accountant, 2)]
    [DataRow(HelpRoles.Viewer, 0)]
    [DataRow(HelpRoles.Cashier, 0)]
    public void GuidesMatchRoleAndFeature(string role, int count)
    {
        var context = Owner with { Role = role };
        Assert.HasCount(count, _service.Search(context, HelpCategory.Guides, ""));
        Assert.IsEmpty(_service.Search(context with { FeatureVersion = 12 }, HelpCategory.Guides, ""));
        var glossary = _service.Search(context with { FeatureVersion = 12 }, HelpCategory.Glossary, "总账");
        Assert.IsEmpty(glossary);
    }

    [TestMethod]
    public void AccountingAndReportSectionsResolveTheirOwnTopics()
    {
        Assert.AreEqual(HelpKeys.Mapping, _service.Resolve(Owner with { SectionKey = "mapping" }).Key);
        Assert.AreEqual(HelpKeys.Opening, _service.Resolve(Owner with { SectionKey = "opening" }).Key);
        Assert.AreEqual(HelpKeys.ReportAuxiliary, _service.Resolve(Owner with { PageKey = HelpKeys.Reports,
            SectionKey = "auxiliary", Role = HelpRoles.Viewer }).Key);
        Assert.AreEqual(HelpKeys.PeriodClosed, _service.Resolve(Owner with { SectionKey = "opening",
            ErrorCode = HelpKeys.PeriodClosed }, 409).Key);
    }

    [TestMethod]
    public void MonthEndChecklistHasSevenSteps()
    {
        var guide = _service.Search(Owner, HelpCategory.Guides, "月末").Single();
        Assert.HasCount(7, guide.Blocks.OfType<HelpSteps>().Single().Steps);
    }

    [TestMethod]
    public void HelpCenterRouteAppearsOnlyInManagement()
    {
        var navigation = new AdminNavigationViewModel();
        navigation.ConfigureAccess(false, false);
        Assert.IsNull(navigation.Select("help-center"));
        navigation.ConfigureAccess(false, true, staffOnly: true);
        Assert.AreEqual("ShopHelpCenter", navigation.Select("help-center")?.Route);
        navigation.ConfigureAccess(true, false);
        Assert.AreEqual("ShopHelpCenter", navigation.Select("help-center")?.Route);
    }

    [TestMethod]
    public void SettlementDifferenceHelpMatchesFinanceEntryPermissions()
    {
        Assert.IsNull(_service.Find(HelpKeys.Difference, Owner with { Role = HelpRoles.Viewer }));
        Assert.IsNotNull(_service.Find(HelpKeys.Difference, Owner with { Role = HelpRoles.Cashier }));
    }

    [TestMethod]
    public void UnselectedMenuSearchIncludesAllTermsGuidesAndSixFinancePages()
    {
        var context = HelpContext.Unselected;
        Assert.HasCount(25, _service.Search(context, HelpCategory.Glossary, null));
        Assert.AreEqual(HelpKeys.TermReopen, _service.Search(context, HelpCategory.Glossary, "反结账").Single().Key);
        Assert.IsNotNull(_service.Find(HelpKeys.TermReopen, context));
        CollectionAssert.AreEquivalent(new[] { HelpKeys.FirstSetup, HelpKeys.DailyWork, HelpKeys.MonthEnd },
            _service.Search(context, HelpCategory.Guides, null).Select(topic => topic.Key).ToArray());
        CollectionAssert.AreEquivalent(new[] { HelpKeys.General, HelpKeys.Cashflow, HelpKeys.Analysis, HelpKeys.Accounting,
                HelpKeys.Vouchers, HelpKeys.Reports, HelpKeys.Close },
            _service.Search(context, HelpCategory.Pages, null).Select(topic => topic.Key).ToArray());
    }

    [TestMethod]
    public void MissingRoleOnBusinessPageDoesNotEnableCatalogMode()
    {
        var context = Owner with { Role = null, FeatureVersion = 0 };
        Assert.IsNull(_service.Find(HelpKeys.Accounting, context));
        Assert.IsNull(_service.Find(HelpKeys.CloseOrReopen, context));
        Assert.AreEqual(HelpKeys.General, _service.Resolve(context).Key);
    }
}
