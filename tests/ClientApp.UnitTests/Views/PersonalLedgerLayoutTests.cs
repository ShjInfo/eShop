using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.PersonalLedger;
using eShop.ClientApp.Views;
using Microsoft.Maui.Controls;

namespace ClientApp.UnitTests.Views;

[TestClass, DoNotParallelize]
public sealed class PersonalLedgerLayoutTests
{
    [TestMethod]
    public void HomeBuildsWithWebCalendarAndKeepsStatisticsAiAndHelpInTheirGroups()
    {
        // No device storage, network or existing account data is used by this regression test.
        var root = Path.Combine(Path.GetTempPath(), "ledger-layout-" + Guid.NewGuid().ToString("N"));
        var page = new PersonalLedgerPage(new CustomerContext(), null!, null!, null!,
            new LedgerStore(Path.Combine(root, "rows")), new LedgerPhotoStore(Path.Combine(root, "photos")),
            new LedgerCategoryStore(Path.Combine(root, "categories")),
            new LedgerPrivacy(() => Task.FromResult(""), _ => Task.CompletedTask));
        var buttons = Walk(page).OfType<Button>().ToArray();
        foreach (var (id, caption, section) in new[] {
            ("LedgerManualEntry", "手工记账", "记账"),
            ("LedgerImport", "导入账单", "记账"),
            ("LedgerSms", "银行短信记账", "记账"),
            ("LedgerPlatform", "读取平台消费", "记账"),
            ("LedgerExportAll", "导出全部流水", "统计与导出"),
            ("LedgerStatistics", "统计与导出", "统计与导出"),
            ("LedgerSync", "多端同步", "同步与安全"),
            ("LedgerWebCalendar", "网页消费日历", "同步与安全"),
            ("PersonalLedgerAi", "AI 操作指导", "偏好与帮助"),
            ("LedgerHelp", "使用说明", "偏好与帮助") })
        {
            var button = buttons.Single(x => x.AutomationId == id);
            Assert.AreEqual(caption, button.Text, id);
            var group = (Grid)button.Parent;
            var sections = (VerticalStackLayout)group.Parent;
            Assert.AreEqual(section, ((Label)sections.Children[sections.Children.IndexOf(group) - 1]).Text, id);
        }
    }

    private static IEnumerable<VisualElement> Walk(VisualElement view)
    {
        yield return view;
        IEnumerable<VisualElement> children = view switch {
            Layout layout => layout.Children.OfType<VisualElement>(),
            ContentPage page => page.Content is {} child ? [child] : [],
            ContentView content => content.Content is {} child ? [child] : [],
            Border border => border.Content is {} child ? [child] : [],
            ScrollView scroll => scroll.Content is {} child ? [child] : [],
            _ => []
        };
        foreach (var child in children)
            foreach (var nested in Walk(child)) yield return nested;
    }
}
