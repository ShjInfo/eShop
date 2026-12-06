using System.Net;
using System.Text.RegularExpressions;
using eShop.Community;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class CustomerCommunityServiceTests
{
    [TestMethod]
    public async Task ProfileEntrySubmitsAndReadsOwnCaseAndRejectsStaleAccountOrDistrict()
    {
        const string path = "/profile/community-service";
        var districtId = Guid.NewGuid();
        var fixture = new WorkspaceBackend
        {
            CustomerCommunity = new(districtId, "隔离试点甲", "测试团长", new("团长办公室", "09:00—17:00", "隔离电话"), [], [])
        };
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: fixture);
        using var browser = host.Browser();
        using var signIn = await browser.GetAsync("/__test/signin/alice");
        var profile = WebUtility.HtmlDecode(await (await browser.GetAsync("/profile")).Content.ReadAsStringAsync());
        StringAssert.Contains(profile, $"href=\"{path}\"");
        StringAssert.Contains(profile, "本小区服务");

        using var page = await browser.GetAsync(path);
        page.EnsureSuccessStatusCode();
        Assert.IsTrue(page.Headers.CacheControl?.NoStore);
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        StringAssert.Contains(html, "测试团长");
        StringAssert.Contains(html, "09:00—17:00");
        string Field(string name) => Regex.Match(html, $"name=\"{name}\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = Field("_handler"),
            ["__RequestVerificationToken"] = Field("__RequestVerificationToken"),
            ["accountSubject"] = Field("accountSubject"),
            ["districtId"] = districtId.ToString(),
            ["kind"] = "投诉",
            ["title"] = "隔离事项",
            ["detail"] = "隔离说明"
        };
        Assert.IsFalse(string.IsNullOrEmpty(fields["_handler"]));
        Assert.IsFalse(string.IsNullOrEmpty(fields["__RequestVerificationToken"]));

        Task<HttpResponseMessage> Post() => browser.SendAsync(new(HttpMethod.Post, $"https://web.test{path}")
            { Content = new FormUrlEncodedContent(fields) });

        fields["districtId"] = Guid.NewGuid().ToString();
        using var rejected = await Post();
        StringAssert.Contains(WebUtility.HtmlDecode(await rejected.Content.ReadAsStringAsync()), "小区服务范围已变更");
        Assert.IsNull(fixture.CommunitySubmission);

        fields["districtId"] = districtId.ToString();
        using var submitted = await Post();
        Assert.AreEqual(HttpStatusCode.Redirect, submitted.StatusCode);
        Assert.AreEqual("隔离事项", fixture.CommunitySubmission?.Name);
        StringAssert.Contains(WebUtility.HtmlDecode(await (await browser.GetAsync(path)).Content.ReadAsStringAsync()), "待受理");

        var pilot = fixture.CustomerCommunity!;
        fixture.CustomerCommunity = pilot with { Work = [pilot.Work.Single() with { State = "办理中" }] };
        StringAssert.Contains(WebUtility.HtmlDecode(await (await browser.GetAsync(path)).Content.ReadAsStringAsync()), "办理中");

        using var switchAccount = await browser.GetAsync("/__test/signin/bob");
        var switched = WebUtility.HtmlDecode(await (await browser.GetAsync(path)).Content.ReadAsStringAsync());
        StringAssert.Contains(switched, "请联系平台或本小区团长核实");
        Assert.IsFalse(switched.Contains("隔离事项"));
        Assert.IsFalse(switched.Contains("团长办公室"));
    }

    [TestMethod]
    public async Task NoticesAndActivitiesAreVisibleToAssignedCustomer()
    {
        var districtId = Guid.NewGuid();
        var fixture = new WorkspaceBackend
        {
            CustomerCommunity = new(districtId, "隔离试点甲", "测试团长",
                new("团长办公室", "09:00—17:00", "隔离电话"),
                [new(Guid.NewGuid(), "活动", "隔离活动", "顾客可见并报名", false, false)], [])
        };
        await using var host = await WorkspaceTestHost.StartAsync(sharedBackend: fixture);
        using var browser = host.Browser();
        using var signIn = await browser.GetAsync("/__test/signin/alice");

        using var page = await browser.GetAsync("/profile/community-service");
        page.EnsureSuccessStatusCode();
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        StringAssert.Contains(html, "小区通知与活动");
        StringAssert.Contains(html, "隔离活动");
        StringAssert.Contains(html, "顾客可见并报名");
        StringAssert.Contains(html, "报名参加");
        StringAssert.Contains(html, "标为已读");
    }
}
