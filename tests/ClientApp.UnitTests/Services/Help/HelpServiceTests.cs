using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Views.Help;
using Microsoft.Maui.Controls;

namespace ClientApp.UnitTests.Services.Help;

[TestClass]
public sealed class HelpServiceTests
{
    private readonly HelpService _service = new();
    private static readonly HelpContext Owner = new(HelpKeys.Accounting, "opening", HelpRoles.Owner, 15, 0, 0, null);

    [TestMethod]
    public void CatalogCoversAllKeysWithValidReciprocalLinksAndShortCopy()
    {
        var keys = typeof(HelpKeys).GetFields().Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!).ToArray();
        CollectionAssert.AreEquivalent(keys, HelpCatalog.All.Select(topic => topic.Key).ToArray());
        Assert.HasCount(keys.Length, keys.Distinct().ToArray());
        foreach (var topic in HelpCatalog.All)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(topic.Title), topic.Key);
            Assert.IsFalse(string.IsNullOrWhiteSpace(topic.Summary), topic.Key);
            Assert.IsTrue(topic.Title.Length <= 28 && topic.Summary.Length <= 60, topic.Key);
            Assert.IsNotEmpty(topic.Blocks, topic.Key);
            Assert.IsFalse(topic.Summary.Contains('{') || topic.Title.Contains('{'), topic.Key);
            foreach (var key in topic.RelatedKeys)
                Assert.Contains(topic.Key, HelpCatalog.Find(key)!.RelatedKeys, topic.Key);
        }
        foreach (var page in new[] { HelpKeys.Cashflow, HelpKeys.Analysis, HelpKeys.Accounting,
                     HelpKeys.Vouchers, HelpKeys.Reports, HelpKeys.Close })
        {
            var steps = HelpCatalog.Find(page)!.Blocks.OfType<HelpSteps>().Single().Steps;
            Assert.IsTrue(steps.Length is >= 3 and <= 5, page);
        }
    }

    [TestMethod]
    public void ResolvesErrorsBeforeSectionPageRoleAndFallback()
    {
        Assert.AreEqual(HelpKeys.OpeningUnbalanced, _service.Resolve(Owner with { ErrorCode = HelpKeys.OpeningUnbalanced }, 409).Key);
        Assert.AreEqual(HelpKeys.Opening, _service.Resolve(Owner).Key);
        Assert.AreEqual(HelpKeys.Accounting, _service.Resolve(Owner with { SectionKey = "missing" }).Key);
        Assert.AreEqual(HelpKeys.RoleOwner, _service.Resolve(Owner with { PageKey = "missing" }).Key);
        Assert.AreEqual(HelpKeys.General, _service.Resolve(Owner with { PageKey = "missing", Role = null }).Key);
    }

    [TestMethod]
    [DataRow(400, HelpKeys.Validation)]
    [DataRow(403, HelpKeys.ReadOnly)]
    [DataRow(409, HelpKeys.Conflict)]
    [DataRow(423, HelpKeys.WritePaused)]
    [DataRow(503, HelpKeys.Unavailable)]
    public void HttpFailuresUseSafeFallback(int status, string key) =>
        Assert.AreEqual(key, _service.ResolveFailure(Owner with { ErrorCode = "unknown" }, status).Key);

    [TestMethod]
    public void UnknownCallbackCodesUseFamilyHelpAndKnownCodesTakePriority()
    {
        Assert.AreEqual(HelpKeys.Untrusted, _service.ResolveFailure(Owner with { ErrorCode = "untrusted_future" }, 401).Key);
        Assert.AreEqual(HelpKeys.UntrustedRefund, _service.ResolveFailure(Owner with { ErrorCode = HelpKeys.UntrustedRefund }, 401).Key);
    }

    [TestMethod]
    public void RoleAndFeatureApplyToDirectKeysErrorsAndRelatedLinks()
    {
        var viewer = Owner with { Role = HelpRoles.Viewer, PageKey = HelpKeys.Cashflow };
        var accountant = Owner with { Role = HelpRoles.Accountant, PageKey = HelpKeys.Close };
        var cashier = Owner with { Role = HelpRoles.Cashier };
        Assert.AreEqual(HelpKeys.RoleCashier, _service.Resolve(cashier).Key);
        Assert.IsNull(_service.Find(HelpKeys.Close, cashier));
        Assert.AreEqual(HelpKeys.Conflict, _service.ResolveFailure(cashier with { ErrorCode = HelpKeys.PeriodClosed }, 409).Key);
        Assert.AreEqual(HelpKeys.RoleViewer, _service.Resolve(viewer with { PageKey = HelpKeys.Accounting }).Key);
        Assert.IsNotNull(_service.Find(HelpKeys.Reports, viewer));
        Assert.IsNull(_service.Find(HelpKeys.Reports, viewer with { FeatureVersion = 12 }));
        Assert.DoesNotContain(HelpKeys.Allocation, _service.Related(_service.Resolve(viewer), viewer).Select(topic => topic.Key));
        Assert.IsNotNull(_service.Find(HelpKeys.Allocation, accountant));
        Assert.IsNotNull(_service.Find(HelpKeys.Reports, accountant));
        Assert.IsNull(_service.Find(HelpKeys.CloseOrReopen, accountant));
        Assert.Contains(HelpKeys.CloseOrReopen, _service.Related(_service.Find(HelpKeys.Close, Owner)!, Owner).Select(topic => topic.Key));
    }

    [TestMethod]
    public void WriteRestrictionExplainsUnavailableUnauthorizedPausedMissingAndClosed()
    {
        Assert.AreEqual(HelpKeys.FeatureUnavailable, _service.WriteRestriction(Owner with { FeatureVersion = 12 }, false, 13)?.Key);
        Assert.AreEqual(HelpKeys.ReadOnly, _service.WriteRestriction(Owner, false, 13)?.Key);
        Assert.AreEqual(HelpKeys.WritePaused, _service.WriteRestriction(Owner with { WriteMode = 2 }, true, 13)?.Key);
        Assert.AreEqual(HelpKeys.PeriodMissing, _service.WriteRestriction(Owner with { PeriodStatus = null }, true, 13, requiresPeriod: true)?.Key);
        Assert.AreEqual(HelpKeys.PeriodClosed, _service.WriteRestriction(Owner with { PeriodStatus = 1 }, true, 13)?.Key);
        Assert.IsNull(_service.WriteRestriction(Owner with { PeriodStatus = 1 }, true, 13, allowClosedPeriod: true));
        Assert.IsNull(_service.WriteRestriction(Owner, true, 13));
    }

    [TestMethod]
    public void HelpControlsConstructWithDistinctAutomationIds()
    {
        var sheet = new HelpSheet(_service);
        var button = new HelpButton(sheet, _service, () => Owner);
        var hint = new HelpHint(sheet, _service, () => Owner, HelpKeys.Opening);
        var error = new HelpErrorCard(sheet, _service, Owner with { ErrorCode = HelpKeys.PeriodClosed });
        Assert.AreEqual("HelpPageButton", button.AutomationId);
        Assert.AreEqual("HelpFieldButton", hint.Children.OfType<Button>().Single().AutomationId);
        var layout = error.Content as VerticalStackLayout;
        Assert.IsNotNull(layout);
        Assert.AreEqual("HelpErrorButton", layout.Children.OfType<Button>().Single().AutomationId);
    }
}
