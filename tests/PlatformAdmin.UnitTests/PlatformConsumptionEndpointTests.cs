using System.Net;
using System.Net.Http.Json;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task PlatformConsumptionRequiresCustomerIdentityAndDefaultsToOff()
    {
        await using var app = await TestAppAsync();
        using var browser = app.GetTestClient();
        const string path = "/api/pos-orders/consumption-calendar";
        using var signedOut = await browser.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.Unauthorized, signedOut.StatusCode);

        browser.DefaultRequestHeaders.Add("X-Test-User", "customer");
        browser.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        using var unlinked = await browser.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.Forbidden, unlinked.StatusCode);

        browser.DefaultRequestHeaders.Add("X-Test-Person", Guid.NewGuid().ToString());
        using var disabled = await browser.GetAsync(path);
        Assert.IsTrue(disabled.Headers.CacheControl?.NoStore);
        Assert.IsFalse((await disabled.Content.ReadFromJsonAsync<PlatformConsumptionMonth>())!.Available);

        app.Services.GetRequiredService<IConfiguration>()["PlatformConsumption:Enabled"] = "true";
        using var available = await browser.GetAsync(path);
        Assert.IsTrue((await available.Content.ReadFromJsonAsync<PlatformConsumptionMonth>())!.Available);
        using var badMonth = await browser.GetAsync(path + "?month=2026-12-02");
        Assert.AreEqual(HttpStatusCode.BadRequest, badMonth.StatusCode);
    }
}
