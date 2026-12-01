using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using eShop.Chat;
namespace eShop.WebApp.UnitTests;
[TestClass]
public sealed class ContactDiscoveryTests
{
    [TestMethod]
    public async Task WebPrivacySettingsRequireCsrfAndTheOriginalAccountAndDoNotEnableDiscoveryImplicitly()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        await browser.GetAsync("/__test/signin/alice");using var page=await browser.GetAsync("/messages/contacts");
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());Assert.Contains("data-discovery-privacy",html);
        var token=Regex.Match(html,"data-contacts data-token=\"([^\"]+)\"").Groups[1].Value;
        var csrf=Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        HttpRequestMessage Request(bool anti=true){var request=new HttpRequestMessage(HttpMethod.Post,"https://web.test/messages/contact-command/discovery-save"){Content=JsonContent.Create(new ContactDiscoverySettingsInput(false,true))};request.Headers.Add("X-Chat-Token",token);if(anti)request.Headers.Add("RequestVerificationToken",csrf);return request;}
        using var missing=await browser.SendAsync(Request(false));Assert.AreEqual(HttpStatusCode.BadRequest,missing.StatusCode);
        Assert.IsFalse(host.Backend.Commerce.DiscoverySettings.AllowPhoneDiscovery);
        using var saved=await browser.SendAsync(Request());saved.EnsureSuccessStatusCode();
        var state=(await saved.Content.ReadFromJsonAsync<ContactDiscoverySettings>())!;Assert.IsTrue(state.AllowPhoneDiscovery);Assert.IsFalse(state.DiscoverContacts);
        await browser.GetAsync("/__test/signin/bob");using var stale=await browser.SendAsync(Request());
        Assert.IsTrue(stale.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);
    }
}
