using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using IdentityServerHost.Quickstart.UI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using eShop.Identity.API.Models;

namespace Identity.UnitTests;

public sealed partial class UnifiedAuthenticationTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BrowserLogoutClearsIdentityCookieWhenDefaultAuthenticationIsBearer(bool directPost)
    {
        var (id, name, _, _) = await CreateUser();
        var phone = await Login(name);
        await using var app = await CreateApp(browserLogoutHarness: true);
        using var client = app.GetTestClient();
        var jar = new CookieContainer();
        async Task<HttpResponseMessage> Get(string path)
        {
            var uri = new Uri(client.BaseAddress!, path);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Cookie", jar.GetCookieHeader(uri));
            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
                foreach (var value in values) jar.SetCookies(uri, value);
            return response;
        }

        using var signin = await Get("/__test/browser/signin/" + id);
        Assert.AreEqual(HttpStatusCode.OK, signin.StatusCode);
        using var before = await Get("/__test/browser/context");
        var state = (await before.Content.ReadFromJsonAsync<BrowserAuthenticationState>())!;
        Assert.IsTrue(state.CookieAuthenticated);
        Assert.IsFalse(state.DefaultAuthenticated, "Browser navigation must reproduce the API Bearer default.");
        using var logout = await Get("/__test/browser/logout/" + directPost);
        Assert.AreEqual(HttpStatusCode.OK, logout.StatusCode);
        Assert.IsTrue(logout.Headers.TryGetValues("Set-Cookie", out var deleted) &&
            deleted.Any(value => value.StartsWith(".AspNetCore.Identity.Application=;", StringComparison.Ordinal)),
            "Logout must expire the Identity SSO cookie, not only the WebApp cookie.");
        using var after = await Get("/__test/browser/context");
        Assert.IsFalse((await after.Content.ReadFromJsonAsync<BrowserAuthenticationState>())!.CookieAuthenticated);
        using var authorize = await Get("/connect/authorize?client_id=webapp&response_type=code&scope=openid&redirect_uri=https%3A%2F%2Fweb.logout.test%2Fsignin-oidc&prompt=none&state=logout-regression");
        Assert.AreEqual(HttpStatusCode.Redirect, authorize.StatusCode);
        Assert.AreEqual("web.logout.test", authorize.Headers.Location!.Host);
        StringAssert.Contains(authorize.Headers.Location.Query, "error=login_required");
        // Ending this browser session must not revoke a separately logged-in phone.
        Assert.AreEqual(id, (await Context(phone.AccessToken)).Subject);
    }

    private sealed record BrowserAuthenticationState(bool DefaultAuthenticated, bool CookieAuthenticated);

    private static void MapBrowserLogoutHarness(WebApplication app)
    {
        app.MapGet("/__test/browser/signin/{id}", async (string id, HttpContext http,
            UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signin) =>
        {
            await signin.SignInAsync((await users.FindByIdAsync(id))!, isPersistent: true);
            return Results.Ok();
        });
        app.MapGet("/__test/browser/context", async Task<IResult> (HttpContext http) =>
            Results.Json(new BrowserAuthenticationState(http.User.Identity?.IsAuthenticated == true,
                (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded)));
        app.MapGet("/__test/browser/logout/{directPost:bool}", async (bool directPost, HttpContext http) =>
        {
            var controller = ActivatorUtilities.CreateInstance<AccountController>(http.RequestServices);
            controller.ControllerContext = new ControllerContext { HttpContext = http };
            if (directPost) await controller.Logout(new LogoutInputModel());
            else await controller.Logout((string)null!);
            return Results.Ok();
        });
    }
}
