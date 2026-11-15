using System.Security.Claims;
using System.Text.Json;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class PlatformAdminIdentityDiagnosticsTests
{
    [TestMethod]
    public async Task AdministratorWithoutPersonBindingReceivesSpecificForbiddenProblem()
    {
        using var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = "/api/platform/shop-applications";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "PlatformAdministrators") }, "verified"));
        context.Response.Body = new MemoryStream();
        var reachedEndpoint = false;
        await PlatformAdminIdentityDiagnostics.CheckAsync(context, _ => { reachedEndpoint = true; return Task.CompletedTask; });
        Assert.IsFalse(reachedEndpoint);
        Assert.AreEqual(403, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.AreEqual("platform_admin.person_binding_missing", problem.RootElement.GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task BoundAdministratorStillPassesThroughNormalAuthorization()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/platform/shop-applications";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "PlatformAdministrators"), new Claim("global_person_id", Guid.NewGuid().ToString()) }, "verified"));
        var reachedAuthorization = false;
        await PlatformAdminIdentityDiagnostics.CheckAsync(context, _ => { reachedAuthorization = true; return Task.CompletedTask; });
        Assert.IsTrue(reachedAuthorization);
        // This diagnostic must never grant access itself or replace live database checks.
    }
}
