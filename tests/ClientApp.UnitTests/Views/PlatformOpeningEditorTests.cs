using eShop.ClientApp.Views;
using eShop.PlatformBilling;

namespace ClientApp.UnitTests.Views;

[TestClass]
public sealed class PlatformOpeningEditorTests
{
    [TestMethod]
    public void OpeningCardDistinguishesMissingDraftAndConfirmedRecords()
    {
        var empty = new PlatformOpeningStatus(null, null, 0, 0);
        Assert.AreEqual("财务期初待办理 · 平台签约主体待确认", PlatformOpeningEditor.StatusText(empty, true));
        var draft = new PlatformOpeningRecord(1, new(2026, 12, 1), 100, 200, 50, 20, 0, 0, 330,
            false, Guid.Empty, DateTime.UtcNow);
        var status = new PlatformOpeningStatus("测试主体", draft, 50, 0);
        Assert.AreEqual("财务期初草稿待确认", PlatformOpeningEditor.StatusText(status));
        Assert.AreEqual("已确认财务期初", PlatformOpeningEditor.StatusText(status with { Record = draft with { Confirmed = true } }));
    }

    [TestMethod]
    public void TrialBalanceAndAmountValidationMatchPlatformOpeningRules()
    {
        Assert.AreEqual((350m, 350m), PlatformOpeningEditor.TrialBalance(100, 200, 50, 20, 0, 0, 330));
        Assert.AreEqual((30m, 30m), PlatformOpeningEditor.TrialBalance(10, 0, 0, 30, 0, 0, -20));
        Assert.IsTrue(PlatformOpeningEditor.TryReadAmount("-20.00", true, out var equity));
        Assert.AreEqual(-20m, equity);
        Assert.IsFalse(PlatformOpeningEditor.TryReadAmount("-20.00", false, out _));
        Assert.IsFalse(PlatformOpeningEditor.TryReadAmount("1.001", false, out _));
        Assert.IsFalse(PlatformOpeningEditor.TryReadAmount("", false, out _));
    }
}
