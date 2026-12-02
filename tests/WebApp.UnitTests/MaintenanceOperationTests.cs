using System.Net;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Maintenance;
using eShop.WebApp.Services.Operations;
namespace eShop.WebApp.UnitTests;
[TestClass]
public sealed class MaintenanceOperationTests
{
    [TestMethod]
    public async Task HeadquartersVoucherGuidanceIsExplicitAndDoesNotWriteJournal()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        host.Backend.Commerce.HeadquartersVoucherFixture=true;
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/admin");
        const string route="/maintenance/platform-finance/journal/guidance";
        var form=await Form(browser,"/maintenance/platform-finance/journal?month=2026-12",route);
        Assert.IsEmpty(host.Backend.Commerce.HeadquartersVoucherQuestions);
        form["PostingDate"]="2026-12-02";
        form["Question"]="股东出资1000元已到账";
        using var response=await Post(browser,route,form);
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        using var answer=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("4001",answer.RootElement.GetProperty("answer").GetProperty("suggestedEntry").GetProperty("lines")[1].GetProperty("accountCode").GetString());
        Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);
        using var swapped=await browser.GetAsync("/__test/signin/finance");
        using var refused=await Post(browser,route,form);
        Assert.IsFalse(refused.IsSuccessStatusCode);
        Assert.HasCount(1,host.Backend.Commerce.HeadquartersVoucherQuestions);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlatformFinanceSplitsSetupBillingAndReconciliationIntoSubpages(bool hasSubject)
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        if (hasSubject) host.Backend.Commerce.PlatformFinanceLegalName = "测试签约公司";
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/admin");

        using var home = await browser.GetAsync("/maintenance");
        Assert.AreEqual(HttpStatusCode.OK, home.StatusCode);
        var homeHtml = await Html(home);
        Assert.Contains("平台财务摘要", homeHtml);
        Assert.Contains("开店数量", homeHtml);
        Assert.Contains("注册用户数", homeHtml);
        Assert.Contains("/maintenance/platform-finance/billing", homeHtml);
        // The detailed fee report moved off the maintenance home.
        Assert.DoesNotContain("平台收费月报", homeHtml);
        // The home keeps the compact summary; the grouped workbench layout belongs to the workbench page.
        Assert.DoesNotContain("finance-wb-flow", homeHtml);
        Assert.Contains("finance-totals", homeHtml);

        using var workbench = await browser.GetAsync("/maintenance/platform-finance");
        Assert.AreEqual(HttpStatusCode.OK, workbench.StatusCode);
        var workbenchHtml = await Html(workbench);
        Assert.Contains("财务工作台", workbenchHtml);
        // The workbench groups metrics, lists todos with entries, shows the flow and recent vouchers.
        Assert.Contains("finance-wb-conclusion", workbenchHtml);
        Assert.Contains("本月收费", workbenchHtml);
        Assert.Contains("平台规模", workbenchHtml);
        Assert.Contains("集采服务费", workbenchHtml);
        Assert.Contains("本月待办", workbenchHtml);
        Assert.Contains("finance-wb-flow", workbenchHtml);
        Assert.Contains("/maintenance/platform-finance/expenses", workbenchHtml);
        Assert.Contains("/maintenance/platform-finance/close", workbenchHtml);
        Assert.Contains("最近凭证", workbenchHtml);

        using var books = await browser.GetAsync("/maintenance/platform-finance/books");
        Assert.AreEqual(HttpStatusCode.OK, books.StatusCode);
        var html = await Html(books);
        var subject = html.IndexOf("id=\"book-subject\"", StringComparison.Ordinal);
        var bank = html.IndexOf("id=\"book-bank\"", StringComparison.Ordinal);
        var opening = html.IndexOf("id=\"book-opening\"", StringComparison.Ordinal);
        Assert.IsTrue(subject >= 0 && subject < bank && bank < opening);
        Assert.AreEqual(hasSubject, html.Contains("name=\"BankLabel\"", StringComparison.Ordinal));
        Assert.AreEqual(hasSubject, html.Contains("name=\"OpeningDate\"", StringComparison.Ordinal));
        Assert.Contains(hasSubject ? "资产是否等于负债加权益？" : "先完成第 1 步确认签约主体", html);
        Assert.DoesNotContain("id=\"fee-account-setup\"", html);

        using var billing = await browser.GetAsync("/maintenance/platform-finance/billing?month=2026-11");
        Assert.AreEqual(HttpStatusCode.OK, billing.StatusCode);
        var billingHtml = await Html(billing);
        Assert.Contains("收费与出账", billingHtml);
        // Sidebar subitem links keep the selected month so context survives menu navigation.
        Assert.Contains("href=\"/maintenance/platform-finance/receipts?month=2026-11\"", billingHtml);
        Assert.Contains("href=\"/maintenance/platform-finance/reconciliation?month=2026-11\"", billingHtml);

        using var filtered = await browser.GetAsync("/maintenance/platform-finance/reconciliation?month=2026-11&shopId=10&page=2");
        Assert.AreEqual(HttpStatusCode.OK, filtered.StatusCode);
        var filteredHtml = await Html(filtered);
        Assert.Contains("href=\"/maintenance/platform-finance/billing?month=2026-11&shopId=10\" title=\"收费与出账\"", filteredHtml);
        Assert.Contains("href=\"/maintenance/platform-finance/receipts?month=2026-11&shopId=10\" title=\"收款与核销\"", filteredHtml);
    }

    [TestMethod]
    public async Task FinanceTaskFiltersAndReceiptScopesLeadToTheSelectedRecords()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        host.Backend.Commerce.PlatformFinanceLayoutFixture = true;
        host.Backend.Commerce.PlatformFinanceLegalName = "验收签约主体";
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/admin");

        const string root = "/maintenance/platform-finance";
        const string month = "2026-11";
        using var billing = await browser.GetAsync($"{root}/billing?month={month}&status=pending");
        Assert.AreEqual(HttpStatusCode.OK, billing.StatusCode);
        var html = await Html(billing);
        Assert.Contains($"action=\"{root}/billing\"", html);
        Assert.Contains($"href=\"{root}/billing?month={month}&status=sales#billing-tasks\"", html);
        Assert.Contains($"href=\"{root}/billing?month={month}&status=tool#billing-tasks\"", html);
        Assert.Contains($"&shopId=40&status=pending#fee-record", html);
        Assert.DoesNotContain("&shopId=30&status=pending#fee-record", html);
        Assert.Contains("#fee-receipts-details", html);

        using var record = await browser.GetAsync($"{root}/billing?month={month}&shopId=40&status=pending");
        var recordHtml = await Html(record);
        Assert.Contains("id=\"fee-record\"", recordHtml);
        Assert.Contains("丁店 · 2026-11 收费资料", recordHtml);

        using var receipts = await browser.GetAsync($"{root}/receipts?month={month}&shopId=10");
        var receiptsHtml = await Html(receipts);
        Assert.Contains("店铺：甲店", receiptsHtml);
        Assert.Contains($"href=\"{root}/receipts?month={month}&shopId=10#legacy\"", receiptsHtml);
        Assert.Contains("BILL-10", receiptsHtml);
        Assert.Contains("LEGACY-10", receiptsHtml);
        Assert.Contains("未收 200.00 元", receiptsHtml);
        Assert.DoesNotContain("BILL-20", receiptsHtml);
        Assert.DoesNotContain("LEGACY-20", receiptsHtml);

        using var expenses = await browser.GetAsync($"{root}/expenses?month={month}");
        var expensesHtml = await Html(expenses);
        Assert.Contains("登记总部已付支出", expensesHtml);
        Assert.Contains($"href=\"{root}/expenses?month={month}#centers\"", expensesHtml);
        Assert.IsTrue(expensesHtml.IndexOf("id=\"headquarters-expenses\"", StringComparison.Ordinal) <
            expensesHtml.IndexOf("id=\"center-summary\"", StringComparison.Ordinal));

        using var close = await browser.GetAsync($"{root}/close?month={month}");
        var closeHtml = await Html(close);
        Assert.Contains($"href=\"{root}/ledger-export?month={month}&format=pdf\"", closeHtml);
        Assert.IsTrue(closeHtml.IndexOf("导出 PDF", StringComparison.Ordinal) <
            closeHtml.IndexOf("<dt>净收益</dt>", StringComparison.Ordinal));
        Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);
    }

    [TestMethod]
    public async Task PlatformFinanceRoleReachesSubpagesButNotAdminModules()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/finance");

        using var home = await browser.GetAsync("/maintenance");
        Assert.AreEqual(HttpStatusCode.OK, home.StatusCode);
        var html = await Html(home);
        Assert.Contains("平台财务摘要", html);
        Assert.Contains("aria-label=\"平台财务\"", html);
        // A finance-only account must not receive the owner's community finance entry.
        Assert.DoesNotContain("小区财务", html);

        using var books = await browser.GetAsync("/maintenance/platform-finance/books");
        Assert.AreEqual(HttpStatusCode.OK, books.StatusCode);
        var booksHtml = await Html(books);
        Assert.DoesNotContain("name=\"BankLabel\"", booksHtml);
        Assert.DoesNotContain("name=\"OpeningDate\"", booksHtml);
        Assert.Contains("平台管理员", booksHtml);

        using var denied = await browser.GetAsync("/maintenance/work/shops");
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [TestMethod]
    public async Task CommunityCenterUsesMapAndSuggestionAndExplicitProtectedSave()
    {
        await using var host=await WorkspaceTestHost.StartAsync();host.Backend.Commerce.MaintenanceCommunityFixture=true;
        using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/admin");
        var url=$"/maintenance/work/districts?id={CommerceBackend.CommunityId}&action=center";
        using var page=await browser.GetAsync(url);Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);
        var html=await Html(page);Assert.Contains("data-location-map",html);Assert.Contains("根据本小区店铺建议中心",html);
        Assert.IsFalse(Regex.IsMatch(html,"type=\"number\"[^>]*name=\"body.center.(latitude|longitude)\""));
        var fields=Fields(html,"/maintenance/work/districts/review");
        Assert.Contains("name=\"body.center.__enabled\" value=\"true\"",html);fields["body.center.__enabled"]="true";
        using var suggestion=await browser.GetAsync($"/maintenance/districts/{CommerceBackend.CommunityId}/center-suggestion");
        Assert.AreEqual(HttpStatusCode.OK,suggestion.StatusCode);Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);
        fields["body.center.latitude"]="36.85";fields["body.center.longitude"]="121.73";fields["body.text"]="根据店铺位置并在地图确认";
        using var review=await Post(browser,"/maintenance/work/districts/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);
        Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);
        var confirm=Fields(await Html(review),"/maintenance/work/districts/execute");confirm["Confirmed"]="true";
        using var saved=await Post(browser,"/maintenance/work/districts/execute",confirm);Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode);
        var written=host.Backend.Commerce.MaintenanceWrites.Single().Body!;Assert.AreEqual("center",written["action"]!.ToString());Assert.AreEqual(36.85,written["center"]!["latitude"]!.GetValue<double>());
        using var captain=await browser.GetAsync("/__test/signin/captain");
        using var denied=await browser.GetAsync(url);Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using var deniedSuggestion=await browser.GetAsync($"/maintenance/districts/{CommerceBackend.CommunityId}/center-suggestion");Assert.AreEqual(HttpStatusCode.Forbidden,deniedSuggestion.StatusCode);
    }
    [TestMethod]
    public void MaintenanceContractsHaveLabelsAndFixedRoutes(){
        IEnumerable<WebOperationField> Fields(IEnumerable<WebOperationField> fields)=>fields.SelectMany(f=>new[]{f}.Concat(Fields(f.Children)).Concat(f.Item is null?[]:Fields([f.Item])));
        var unknown=WebMaintenanceCatalog.Modules.SelectMany(m=>m.Actions).SelectMany(a=>Fields(WebMaintenanceService.Schema(a))).Where(f=>!f.Hidden&&!WebOperationText.Known(f.Name)).Select(f=>f.Name).Distinct().ToArray();Assert.IsEmpty(unknown,string.Join(",",unknown));
        Assert.IsTrue(WebMaintenanceCatalog.Modules.SelectMany(m=>m.Views.Select(v=>v.Path).Concat(m.Actions.Select(a=>a.Path))).All(path=>(path.StartsWith("api/",StringComparison.Ordinal)||path.StartsWith("catalog:api/",StringComparison.Ordinal))&&!path.Contains("..",StringComparison.Ordinal)));
    }
    [TestMethod]
    public async Task MaintenanceRequiresLiveAdminAndProtectsRevisionAndUnknownOutcome(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var deniedLogin=await browser.GetAsync("/__test/signin/alice");using var denied=await browser.GetAsync("/maintenance/work/shops");Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using var login=await browser.GetAsync("/__test/signin/admin");var fields=await Form(browser,"/maintenance/work/shops?view=shops&id=10&action=status","/maintenance/work/shops/review");fields["body.isDisabled"]="true";fields["body.reason"]="明确停用依据";fields["body.expectedRevision"]="999";
        using var review=await Post(browser,"/maintenance/work/shops/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);var confirm=Fields(await Html(review),"/maintenance/work/shops/execute");
        using var noConfirmation=await Post(browser,"/maintenance/work/shops/execute",confirm);Assert.AreEqual(HttpStatusCode.BadRequest,noConfirmation.StatusCode);confirm["Confirmed"]="true";host.Backend.Commerce.LoseMaintenanceResponse=true;
        using var lost=await Post(browser,"/maintenance/work/shops/execute",confirm);Assert.AreEqual(HttpStatusCode.ServiceUnavailable,lost.StatusCode);Assert.AreEqual(3,host.Backend.Commerce.MaintenanceWrites.Single().Body!["expectedRevision"]!.GetValue<int>());
        using var retry=await Post(browser,"/maintenance/work/shops/execute",confirm);Assert.AreEqual(HttpStatusCode.Conflict,retry.StatusCode);Assert.HasCount(1,host.Backend.Commerce.MaintenanceWrites);
    }
    [TestMethod]
    public async Task CommunityCommandsKeepDistrictVersionAndFixedAction(){
        await using var host=await WorkspaceTestHost.StartAsync();host.Backend.Commerce.MaintenanceCommunityFixture=true;using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/captain");
        var fields=await Form(browser,$"/maintenance/work/community-work?id={CommerceBackend.WorkId}&action=work","/maintenance/work/community-work/review");fields["body.text"]="已核实，开始办理";fields["body.state"]="办理中";fields["body.version"]="999";fields["body.action"]="execute";
        using var review=await Post(browser,"/maintenance/work/community-work/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);var confirm=Fields(await Html(review),"/maintenance/work/community-work/execute");confirm["Confirmed"]="true";
        using var result=await Post(browser,"/maintenance/work/community-work/execute",confirm);Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);var written=host.Backend.Commerce.MaintenanceWrites.Single().Body!;Assert.AreEqual("work",written["action"]!.ToString());Assert.AreEqual(7,written["version"]!.GetValue<int>());
        using var foreign=await browser.GetAsync("/maintenance/work/community-work?districtId=88888888-8888-8888-8888-888888888888");Assert.AreEqual(HttpStatusCode.Forbidden,foreign.StatusCode);
    }
    [TestMethod]
    public async Task ResetPasswordProofIsMaskedAndOneTimeResultIsNotCached(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/admin");var fields=await Form(browser,"/maintenance/work/customers?id=target&action=reset","/maintenance/work/customers/review");fields["body.adminPassword"]=" synthetic password ";fields["body.reason"]="测试客户申请重设";
        using var review=await Post(browser,"/maintenance/work/customers/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);var html=await Html(review);Assert.DoesNotContain("synthetic password",html);var confirm=Fields(html,"/maintenance/work/customers/execute");confirm["Confirmed"]="true";
        using var result=await Post(browser,"/maintenance/work/customers/execute",confirm);Assert.Contains("SYNTHETIC-ONE-TIME-CODE",await Html(result));Assert.AreEqual(" synthetic password ",host.Backend.Commerce.MaintenanceWrites.Single().Body!["adminPassword"]!.ToString());
        using var replay=await Post(browser,"/maintenance/work/customers/execute",confirm);Assert.DoesNotContain("SYNTHETIC-ONE-TIME-CODE",await Html(replay));Assert.HasCount(1,host.Backend.Commerce.MaintenanceWrites);
    }
    [TestMethod]
    public async Task DistrictRenameRetainsCaptainAndRoleChangesRetainExpectedRoles(){
        await using var host=await WorkspaceTestHost.StartAsync();host.Backend.Commerce.MaintenanceCommunityFixture=true;using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/admin");
        var fields=await Form(browser,"/maintenance/work/districts?id=77777777-7777-7777-7777-777777777777&action=configure","/maintenance/work/districts/review");fields["body.name"]="新小区名称";fields["body.active"]="true";fields["body.text"]="更名依据";fields["body.personId"]="bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
        using var review=await Post(browser,"/maintenance/work/districts/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);var confirm=Fields(await Html(review),"/maintenance/work/districts/execute");confirm["Confirmed"]="true";using var result=await Post(browser,"/maintenance/work/districts/execute",confirm);Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);Assert.AreEqual("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",host.Backend.Commerce.MaintenanceWrites.Single().Body!["personId"]!.ToString());
        var roles=await Form(browser,"/maintenance/work/customer-roles?view=accounts&id=target&action=roles","/maintenance/work/customer-roles/review");roles["body.roles.__count"]="1";roles["body.roles.0.__present"]="true";roles["body.roles.0"]="Cashier";roles["body.reason"]="岗位已核实";roles["body.expectedRoles.__count"]="0";
        using var roleReview=await Post(browser,"/maintenance/work/customer-roles/review",roles);Assert.AreEqual(HttpStatusCode.OK,roleReview.StatusCode);var roleConfirm=Fields(await Html(roleReview),"/maintenance/work/customer-roles/execute");roleConfirm["Confirmed"]="true";using var roleResult=await Post(browser,"/maintenance/work/customer-roles/execute",roleConfirm);Assert.AreEqual(HttpStatusCode.OK,roleResult.StatusCode);Assert.AreEqual("Registered",host.Backend.Commerce.MaintenanceWrites.Last().Body!["expectedRoles"]![0]!.ToString());
    }
    [TestMethod]
    public async Task PlatformTemplatesUseCatalogAndHelpUsesClientAppContent(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/admin");
        using var templates=await browser.GetAsync("/maintenance/work/template-products");Assert.AreEqual(HttpStatusCode.OK,templates.StatusCode,await templates.Content.ReadAsStringAsync());Assert.Contains("平台模板测试商品",await Html(templates));
        using var help=await browser.GetAsync("/maintenance/help");Assert.AreEqual(HttpStatusCode.OK,help.StatusCode,await help.Content.ReadAsStringAsync());Assert.Contains("财务核算怎么用",await Html(help));
    }
    private static async Task<Dictionary<string,string>> Form(TestBrowser browser,string path,string action){using var response=await browser.GetAsync(path);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());return Fields(await Html(response),action);}
    private static Dictionary<string,string> Fields(string html,string action){var form=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains("action=\""+action+"\""));return new[]{"Token","__RequestVerificationToken"}.ToDictionary(k=>k,k=>Regex.Match(form,"name=\""+k+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);}
    private static async Task<string> Html(HttpResponseMessage response)=>WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    private static Task<HttpResponseMessage> Post(TestBrowser browser,string path,Dictionary<string,string> fields)=>browser.SendAsync(new(HttpMethod.Post,"https://web.test"+path){Content=new FormUrlEncodedContent(fields)});
}
