using System.Net;
using System.Net.Http.Json;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class WorkspaceTests
{
    [TestMethod]
    public async Task OperationsBrandUsesAuthorizedOperationShopAndPreservesBrowsingShop()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var browse=await browser.SelectAsync("browse","20");
        foreach(var path in new[]{"/operations","/operations/business-hours"})
        {
            using var page=await browser.GetAsync(path);var html=await page.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK,page.StatusCode,path);
            Assert.Contains("/map/shops/10/design-public/logo",html,path);
            Assert.DoesNotContain("/map/shops/20/design-public/logo",html,path);
            Assert.Contains("data-cart-entry-shop=\"10\"",html,path);
        }
        var state=await browser.ContextAsync();Assert.AreEqual(20,state.BrowseShop?.Id);Assert.AreEqual(10,state.OperationShop?.Id);
        using var cartEntry=await browser.SelectAsync("browse","10","/cart");
        Assert.AreEqual("/cart",cartEntry.Headers.Location!.OriginalString);
        Assert.AreEqual(10,(await browser.ContextAsync()).BrowseShop?.Id);
    }
    [TestMethod]
    public async Task AutomaticShopContextHasNoManualSwitcherAcrossCustomerPages()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var entered=await browser.SelectAsync("browse","10");
        foreach(var path in new[]{"/profile","/cart","/user/orders","/profile/points","/operations","/shops?kind=browse","/shops?kind=operations"})
        {
            using var page=await browser.GetAsync(path);var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
            Assert.AreEqual(HttpStatusCode.OK,page.StatusCode,path);
            Assert.DoesNotContain("shop-context-bar",html,path);
            Assert.DoesNotContain("切换店铺",html,path);Assert.DoesNotContain("切换经营店铺",html,path);
            Assert.DoesNotContain("选择此店",html,path);Assert.DoesNotContain("重新选择店铺",html,path);
            if (path == "/profile") Assert.DoesNotContain("aria-label=\"站内私信\"", html);
        }
        var state=await browser.ContextAsync();Assert.AreEqual(10,state.BrowseShop?.Id);Assert.AreEqual(10,state.OperationShop?.Id);
        using var left = await browser.SelectAsync("browse", "", "/profile");
        using var overview = await browser.GetAsync("/profile");
        var platformProfile = WebUtility.HtmlDecode(await overview.Content.ReadAsStringAsync());
        Assert.DoesNotContain("aria-label=\"站内私信\"", platformProfile);
        Assert.Contains("data-message-workspace-link", platformProfile);
    }
    [TestMethod]
    public async Task ShopHomeUsesShopBrandCategoriesAndLeaveKeepsLogin()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var selected=await browser.SelectAsync("browse","10");
        using var page=await browser.GetAsync("/?shop=10&product=7");var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("/map/shops/10/design-public/logo",html);Assert.Contains("本店日用",html);Assert.Contains("本店食品",html);
        Assert.Contains("category=",html);Assert.Contains("/context/shop/leave",html);Assert.Contains("退店",html);Assert.DoesNotContain("action=\"/user/logout\"",html);
        using var token=await browser.GetAsync("/__test/token");
        using var leave=await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post,"https://web.test/context/shop/leave"){Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"__RequestVerificationToken",(await token.Content.ReadFromJsonAsync<string>())!}})});
        Assert.AreEqual(HttpStatusCode.Redirect,leave.StatusCode);Assert.AreEqual("/",leave.Headers.Location!.OriginalString);
        var state=await browser.ContextAsync();Assert.IsTrue(state.SignedIn);Assert.IsNull(state.BrowseShop);
    }
    public TestContext TestContext { get; set; } = null!;
    [TestMethod]
    public async Task UnifiedNavigationPreservesOwnerAndStaffEntrances()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var owner=await browser.GetAsync("/__test/signin/alice");
        using var operations=await browser.GetAsync("/operations");
        var html=WebUtility.HtmlDecode(await operations.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.OK,operations.StatusCode);
        Assert.Contains("data-navigation-key=\"operations\"",html);
        Assert.Contains("搜索经营菜单",html);Assert.Contains("href=\"/operations/business-hours\"",html);
        using var profile=await browser.GetAsync("/profile");
        html=WebUtility.HtmlDecode(await profile.Content.ReadAsStringAsync());
        Assert.Contains("data-navigation-key=\"profile\"",html);Assert.Contains("搜索我的菜单",html);
        Assert.Contains("href=\"/operations\"",html);Assert.DoesNotContain("href=\"/maintenance\"",html);
        using var staff=await browser.GetAsync("/__test/signin/bob");
        using var selected=await browser.SelectAsync("operations","20");
        using var staffPage=await browser.GetAsync("/operations");
        html=WebUtility.HtmlDecode(await staffPage.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.OK,staffPage.StatusCode);
        Assert.Contains("搜索经营菜单",html);Assert.Contains("workspace-menu-icon",html);
        Assert.DoesNotContain("href=\"/operations/business-hours\"",html);
        Assert.DoesNotContain("href=\"/operations/card-template\"",html);
    }
    [TestMethod]
    public async Task AnonymousCanUsePublicEntrancesButProtectedRoutesChallenge()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var profile = await browser.GetAsync("/profile");
        Assert.AreEqual(HttpStatusCode.OK, profile.StatusCode);
        var html = WebUtility.HtmlDecode(await profile.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.Contains("街图", html); Assert.Contains("商汇", html); Assert.Contains("我的", html);
        Assert.DoesNotContain("href=\"/maintenance\"", html); Assert.DoesNotContain("href=\"/operations\"", html);
        // The platform header may read the public festival display without a user token.
        string[] publicCalls = [":/api/festivals/public"];
        CollectionAssert.AreEqual(publicCalls, host.Backend.Calls);
        foreach (var path in new[] { "/shops", "/operations", "/maintenance", "/profile/details", "/messages/chats" })
        {
            using var response = await browser.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, path);
            Assert.AreEqual("identity.test", response.Headers.Location!.Host);
            CollectionAssert.AreEqual(publicCalls, host.Backend.Calls, path);
            Assert.HasCount(0, host.Backend.Commerce.Calls, path);
        }
    }

    [TestMethod]
    public async Task MessagesShowAcceptedContactsInTheirOwnCollapsibleSidebar()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");

        using var overview = await browser.GetAsync("/profile");
        var profile = WebUtility.HtmlDecode(await overview.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.DoesNotContain("message-contacts-drawer", profile);
        Assert.DoesNotContain("href=\"/messages/contacts\"", profile);
        Assert.AreEqual(0, host.Backend.Commerce.ContactReads);

        using var list = await browser.GetAsync("/messages/chats");
        var html = WebUtility.HtmlDecode(await list.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual(HttpStatusCode.OK, list.StatusCode, html);
        Assert.Contains("站内私信", html);
        Assert.DoesNotContain("profile-menu-drawer", html);
        Assert.Contains("class=\"operations-content message-workspace-content\"", html);
        Assert.Contains("aria-controls=\"message-contacts-drawer-sidebar\"", html);
        Assert.Contains("data-contact-list-search", html);
        var contactId = CommerceBackend.TestContactId;
        Assert.Contains($"href=\"/messages/contacts/{contactId:D}/private\"", html);
        Assert.Contains("管理通讯录", html);
        Assert.Contains("全部信件与通知", html);
        Assert.Contains("最新配送说明", html);
        Assert.Contains("系统维护通知", html);
        Assert.Contains("5分钟前", html);
        Assert.Contains("data-state=\"offline\"", html);
        Assert.Contains("data-state=\"online\"", html);
        Assert.Contains($"href=\"/messages/{CommerceBackend.TestNoticeThread:D}\"", html);
        Assert.DoesNotContain("待同意的联系人", html);

        using var noToken = await browser.SendAsync(new(HttpMethod.Post, "https://web.test/messages/directory/presence")
        { Content = new FormUrlEncodedContent([]) });
        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);

        var presenceForm = System.Text.RegularExpressions.Regex.Match(html,
            "data-message-directory-presence[^>]*>.*?name=\"Token\" value=\"([^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.IsTrue(presenceForm.Success);
        using var antiforgery = await browser.GetAsync("/__test/token");
        using var presence = await browser.SendAsync(new(HttpMethod.Post, "https://web.test/messages/directory/presence")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = (await antiforgery.Content.ReadFromJsonAsync<string>())!,
                ["Token"] = presenceForm.Groups[1].Value
            })
        });
        Assert.AreEqual(HttpStatusCode.OK, presence.StatusCode);
        using var states = await presence.Content.ReadFromJsonAsync<System.Text.Json.JsonDocument>();
        Assert.AreEqual(2, states!.RootElement.GetArrayLength());
        Assert.AreEqual("5分钟前", states.RootElement[0].GetProperty("presence").GetProperty("elapsed").GetString());

        using var selection = await browser.GetAsync($"/messages/chats?contact={contactId:D}");
        Assert.AreEqual(HttpStatusCode.OK, selection.StatusCode);
        var selected = WebUtility.HtmlDecode(await selection.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.Contains("aria-current=\"true\"", selected);
        Assert.Contains("aria-label=\"统一会话\"", selected);
        Assert.Contains($"href=\"/messages/contacts/{contactId:D}/private\"", selected);
        Assert.Contains($"href=\"/messages/contacts/{contactId:D}/witness\"", selected);
        Assert.Contains("data-private-chat", selected);
        Assert.DoesNotContain("data-chat-list-items", selected);

        using var compose = await browser.GetAsync($"/messages/compose?contact={contactId:D}");
        Assert.AreEqual(HttpStatusCode.OK, compose.StatusCode);
        var form = WebUtility.HtmlDecode(await compose.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.Contains("已同意的联系人", form);
        Assert.Contains("由后端核验收件身份",form);
        Assert.DoesNotContain("id=\"recipient-name\"",form);

        using var pending = await browser.GetAsync("/messages/compose?contact=c3333333-3333-3333-3333-333333333333");
        var rejected = await pending.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.DoesNotContain("id=\"recipient-name\"", rejected);

        using var chat = await browser.GetAsync($"/messages/contacts/{contactId:D}/private");
        Assert.AreEqual(HttpStatusCode.OK, chat.StatusCode);
        // Five message workspace requests each load one account-scoped contacts snapshot;
        // the always-available request panel shares it with the current page.
        Assert.AreEqual(5, host.Backend.Commerce.ContactReads);
        Assert.AreEqual(6, host.Backend.Commerce.DirectoryReads);
    }

    [TestMethod]
    public async Task LoginUsesCodePkceAndShopScopesWithLocalReturnOnly()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var response = await browser.GetAsync("/user/login?returnUrl=https%3A%2F%2Fevil.test&switchAccount=true");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var query = Uri.UnescapeDataString(response.Headers.Location!.Query);
        Assert.Contains("response_type=code", query); Assert.Contains("code_challenge=", query);
        Assert.Contains("prompt=login", query); Assert.Contains("shops", query); Assert.Contains("platform-admin", query);
        Assert.Contains("machine_id=web-", query);
        Assert.Contains("/user/login/complete", query);
        using var scope = host.App.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        foreach (var prefix in new[] { options.CorrelationCookie.Name!, options.NonceCookie.Name! })
        {
            var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(prefix, StringComparison.Ordinal));
            StringAssert.Contains(cookie, "max-age=600");
            StringAssert.Contains(cookie, "path=/user/login");
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, "/user/login");
        request.Headers.Add("Cookie", $"{options.CorrelationCookie.Name}old=N; {options.NonceCookie.Name}old=N; eshop.unrelated=keep");
        using var retryClient = host.App.GetTestClient();
        using var retry = await retryClient.SendAsync(request, TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, retry.StatusCode);
        var retryCookies = retry.Headers.GetValues("Set-Cookie").ToArray();
        foreach (var prefix in new[] { options.CorrelationCookie.Name!, options.NonceCookie.Name! })
        {
            Assert.IsTrue(retryCookies.Any(cookie => cookie.StartsWith(prefix + "old=;", StringComparison.Ordinal) &&
                cookie.Contains("path=/user/login", StringComparison.Ordinal)));
            Assert.IsTrue(retryCookies.Any(cookie => cookie.StartsWith(prefix, StringComparison.Ordinal) &&
                !cookie.StartsWith(prefix + "old=", StringComparison.Ordinal) && cookie.Contains("max-age=600", StringComparison.Ordinal)));
        }
        Assert.IsFalse(retryCookies.Any(cookie => cookie.StartsWith("eshop.unrelated=", StringComparison.Ordinal)));
        Assert.IsFalse(options.MapInboundClaims);
        Assert.IsTrue(options.UsePkce);
        Assert.AreEqual("/profile", WebLocalUrl.Normalize("https://evil.test"));
    }

    [TestMethod]
    public async Task ShopFormsRejectCsrfAndForeignOrInvalidSelections()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var noToken = await browser.SelectAsync("operations", "10", antiforgery: false);
        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var forbidden = await browser.SelectAsync("operations", "20");
        Assert.AreEqual(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var invalid = await browser.SelectAsync("unexpected", "10");
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var unknown = await browser.SelectAsync("browse", "999");
        Assert.AreEqual(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.AreEqual(10,(await browser.ContextAsync()).OperationShop?.Id);
    }

    [TestMethod]
    public async Task BrowsingAndOperatingRemainIndependentAndClearSeparately()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var operations = await browser.SelectAsync("operations", "10");
        Assert.AreEqual(HttpStatusCode.Redirect, operations.StatusCode);
        using var browse = await browser.SelectAsync("browse", "20", "/map");
        var state = await browser.ContextAsync();
        Assert.AreEqual(10, state.OperationShop?.Id); Assert.AreEqual(20, state.BrowseShop?.Id);
        using var clear = await browser.SelectAsync("browse", "", "/profile");
        state = await browser.ContextAsync();
        Assert.IsNull(state.BrowseShop); Assert.AreEqual(10, state.OperationShop?.Id);
        using var clearOperation = await browser.SelectAsync("operations", "");
        Assert.AreEqual(10,(await browser.ContextAsync()).OperationShop?.Id);
    }

    [TestMethod]
    public async Task ShopPostHistoryOrLoginReturnResumesPublicMallWithoutChangingShop()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        const string target="/?shop=20&product=3";
        using var anonymous=await browser.GetAsync("/context/shop?returnUrl="+Uri.EscapeDataString(target));
        Assert.AreEqual(HttpStatusCode.Redirect,anonymous.StatusCode);
        Assert.AreEqual(target,anonymous.Headers.Location!.OriginalString);
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var selected=await browser.SelectAsync("browse","10");
        using var resumed=await browser.GetAsync("/context/shop?returnUrl="+Uri.EscapeDataString(target));
        Assert.AreEqual(target,resumed.Headers.Location!.OriginalString);
        Assert.AreEqual(10,(await browser.ContextAsync()).BrowseShop?.Id);
        using var direct=await browser.GetAsync("/context/shop");Assert.AreEqual("/",direct.Headers.Location!.OriginalString);
        using var external=await browser.GetAsync("/context/shop?returnUrl=https%3A%2F%2Fevil.test");Assert.AreEqual("/",external.Headers.Location!.OriginalString);
        using var changed=await browser.SelectAsync("browse","20",target);
        Assert.AreEqual(target,changed.Headers.Location!.OriginalString);
        Assert.AreEqual(20,(await browser.ContextAsync()).BrowseShop?.Id);
    }

    [TestMethod]
    public async Task OwnerUsesUniqueOwnShopImmediatelyWithoutSelectingOrChangingBrowseShop()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        var state=await browser.ContextAsync();Assert.AreEqual(10,state.OperationShop?.Id);Assert.IsNull(state.BrowseShop);
        using var page=await browser.GetAsync("/operations");var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);Assert.Contains("/map/shops/10/design-public/logo",html);Assert.Contains("/operations/work/orders",html);Assert.DoesNotContain("切换经营店铺",html);Assert.DoesNotContain("选择经营店铺",html);
        Assert.DoesNotContain("shop-context-bar",html);
    }

    [TestMethod]
    public async Task AccountSwitchCannotReusePreviousAccountShopCookies()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var alice = await browser.GetAsync("/__test/signin/alice");
        using var selected = await browser.SelectAsync("operations", "10");
        using var bob = await browser.GetAsync("/__test/signin/bob");
        var state = await browser.ContextAsync();
        Assert.IsNull(state.OperationShop); Assert.AreEqual(20, state.OperationShops.Single().Id);
        using var denied = await browser.SelectAsync("operations", "10");
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        using var allowed = await browser.SelectAsync("operations", "20");
        Assert.AreEqual(HttpStatusCode.Redirect, allowed.StatusCode);
    }

    [TestMethod]
    public async Task RevokedShopAndChangedRoleCannotUseAStoredSelection()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var selected = await browser.SelectAsync("operations", "10");
        host.Backend.RevokeShop = true;
        var state = await browser.ContextAsync(); Assert.IsNull(state.OperationShop); Assert.IsFalse(state.CanOperate);
        using var page = await browser.GetAsync("/operations"); Assert.AreEqual(HttpStatusCode.Forbidden, page.StatusCode);
        host.Backend.RevokeShop = false; host.Backend.RoleChanged = true;
        using var changed = await browser.SelectAsync("operations", "10"); Assert.AreEqual(HttpStatusCode.Conflict, changed.StatusCode);
    }

    [TestMethod]
    public async Task LiveAuthorityOverridesStaleAdminClaimsAndRestrictsDirectNavigation()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var state = await browser.ContextAsync(); Assert.IsFalse(state.CanMaintain);
        using var page = await browser.GetAsync("/maintenance"); Assert.AreEqual(HttpStatusCode.Forbidden, page.StatusCode);
        using var captain = await browser.GetAsync("/__test/signin/captain");
        state = await browser.ContextAsync(); Assert.IsTrue(state.CanMaintain); Assert.IsTrue(state.IsCommunityCaptain); Assert.IsFalse(state.IsPlatformAdmin);
        using var allowed = await browser.GetAsync("/maintenance"); Assert.AreEqual(HttpStatusCode.OK, allowed.StatusCode);
    }

    [TestMethod]
    public async Task RevokedAndExpiredSessionsLoseTheirOldContext()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var selected = await browser.SelectAsync("operations", "10");
        host.Backend.RevokeAlice = true;
        using var revoked = await browser.GetAsync("/__test/context"); Assert.AreEqual(HttpStatusCode.Redirect, revoked.StatusCode);
        Assert.IsFalse(browser.Cookies.GetCookies(new Uri("https://web.test" )).Cast<Cookie>().Any(c => c.Name == "eshop.shop.operations"));
        using var expiredLogin = await browser.GetAsync("/__test/signin/expired");
        using var expired = await browser.GetAsync("/__test/context"); Assert.AreEqual(HttpStatusCode.Redirect, expired.StatusCode);
    }

    [TestMethod]
    public async Task AuthorityOutageBlocksStalePermissionsWithoutDeletingLogin()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/admin");
        host.Backend.IdentityUnavailable = true;
        using var unavailable = await browser.GetAsync("/maintenance");
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.IsNull(unavailable.Headers.Location);
        Assert.IsFalse(unavailable.Headers.TryGetValues("Set-Cookie", out _));
        host.Backend.IdentityUnavailable = false;
        using var recovered = await browser.GetAsync("/maintenance"); Assert.AreEqual(HttpStatusCode.OK, recovered.StatusCode);
    }

    [TestMethod]
    public async Task OldScopeOrPlatformOutageCannotManufactureShopPermissions()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var oldLogin = await browser.GetAsync("/__test/signin/old");
        var state = await browser.ContextAsync(); Assert.IsFalse(state.CanOperate); Assert.IsNotNull(state.OperationsError);
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var selected = await browser.SelectAsync("operations", "10");
        host.Backend.PlatformUnavailable = true;
        state = await browser.ContextAsync(); Assert.IsNull(state.OperationShop); Assert.IsFalse(state.CanOperate);
        using var page = await browser.GetAsync("/operations"); Assert.AreEqual(HttpStatusCode.ServiceUnavailable, page.StatusCode);
    }

    [TestMethod]
    public async Task TamperedCookieIsIgnoredAndCookieIsHttpOnly()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var selected = await browser.SelectAsync("operations", "10");
        var selection = browser.Cookies.GetCookies(new Uri("https://web.test")).Cast<Cookie>().Single(c => c.Name == "eshop.shop.operations");
        Assert.IsTrue(selection.HttpOnly); Assert.IsTrue(selection.Secure);
        browser.Cookies.SetCookies(new Uri("https://web.test"), "eshop.shop.operations=tampered; Path=/");
        // The cookie cannot select another shop; the live directory still identifies the owner's unique shop.
        Assert.AreEqual(10,(await browser.ContextAsync()).OperationShop?.Id);
    }

    [TestMethod]
    public async Task AdminNavigationRendersAllFiveEntrancesAndAuthorizedShopBrand()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/admin");
        using var selected = await browser.SelectAsync("operations", "10");
        host.Backend.WriteMode = 2;
        using var page = await browser.GetAsync("/operations"); Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        var rawHtml = await page.Content.ReadAsStringAsync(TestContext.CancellationToken);
        var html = WebUtility.HtmlDecode(rawHtml);
        foreach (var title in new[] { "街图", "商汇", "我的", "维护", "经营", "库存与调整", "会计凭证", "采购管理" }) Assert.Contains(title, html);
        Assert.Contains("/map/shops/10/design-public/logo", html);
        var context = await browser.ContextAsync();
        Assert.AreEqual(10, context.OperationShop?.Id);
        Assert.AreEqual("春风便利店", context.OperationShop?.Name);
        Assert.IsTrue(page.Headers.CacheControl?.NoStore);
        Assert.DoesNotContain("&amp;amp;", rawHtml);
        Assert.DoesNotContain("shop-context-bar", rawHtml);
    }

    [TestMethod]
    public async Task LogoutRequiresPostAndAntiforgeryThenClearsShopCookies()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var selected = await browser.SelectAsync("operations", "10");
        using var get = await browser.GetAsync("/user/logout"); Assert.AreEqual(HttpStatusCode.MethodNotAllowed, get.StatusCode);
        using var noToken = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://web.test/user/logout") { Content = new FormUrlEncodedContent([]) });
        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var tokenResponse = await browser.GetAsync("/__test/token");
        var token = (await tokenResponse.Content.ReadFromJsonAsync<string>(TestContext.CancellationToken))!;
        using var logout = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://web.test/user/logout")
        { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }) });
        Assert.AreEqual(HttpStatusCode.Redirect, logout.StatusCode);
        var endSession = logout.Headers.Location!;
        Assert.AreEqual("/identity/connect/endsession", endSession.AbsolutePath);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(endSession.Query);
        Assert.AreEqual("identity-token-alice", query["id_token_hint"].ToString());
        Assert.AreEqual("https://web.test/signout-callback-oidc", query["post_logout_redirect_uri"].ToString());
        Assert.IsFalse(browser.Cookies.GetCookies(new Uri("https://web.test")).Cast<Cookie>().Any(c => c.Name == "eshop.shop.operations"));
        using var profile = await browser.GetAsync("/profile");
        var html = await profile.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.DoesNotContain("退出登录", html);
        using var context = await browser.GetAsync("/__test/context");
        Assert.AreEqual(HttpStatusCode.Redirect, context.StatusCode, "Protected content must challenge again after logout.");
    }

    [DataRow("https://evil.test")]
    [DataRow("//evil.test")]
    [DataRow("/\\evil.test")]
    [DataRow("/%2f%2fevil.test")]
    [DataRow("/%5cevil.test")]
    [DataRow("/%0d%0aLocation:evil")]
    [DataRow("relative")]
    [TestMethod]
    public void ReturnUrlsRejectOpenRedirectsAndHeaderControls(string value) => Assert.AreEqual("/profile", WebLocalUrl.Normalize(value));

    [TestMethod]
    public async Task SelectionRedirectRejectsExternalTargetAndKeepsValidLocalQuery()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var external = await browser.SelectAsync("operations", "10", "//evil.test");
        Assert.AreEqual("/operations", external.Headers.Location!.OriginalString);
        using var local = await browser.SelectAsync("browse", "20", "/map?tab=shops");
        Assert.AreEqual("/map?tab=shops", local.Headers.Location!.OriginalString);
    }
}
