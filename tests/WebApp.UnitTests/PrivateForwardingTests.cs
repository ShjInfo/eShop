using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class PrivateForwardingTests
{
    [TestMethod]
    public async Task ForwardTargetsOnlyReturnAcceptedContactsAndRequireCsrfAndCapturedAccount()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var page = await browser.GetAsync($"/messages/contacts/{CommerceBackend.TestContactId:D}/private");
        page.EnsureSuccessStatusCode();
        var html = await page.Content.ReadAsStringAsync();
        string Attribute(string name) => WebUtility.HtmlDecode(Regex.Match(html, name + "=\"([^\"]+)\"").Groups[1].Value);
        var token = Attribute("data-token");
        var csrf = WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        Assert.IsFalse(string.IsNullOrWhiteSpace(token));
        HttpRequestMessage Request(bool anti = true, Guid? source = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"https://web.test/messages/private-forward-targets/{source ?? CommerceBackend.TestContactId:D}");
            request.Headers.Add("X-Chat-Token", token);
            if (anti) request.Headers.Add("RequestVerificationToken", csrf);
            return request;
        }
        using var missingCsrf = await browser.SendAsync(Request(false));
        Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        using var wrongSource = await browser.SendAsync(Request(source: Guid.NewGuid()));
        Assert.AreEqual(HttpStatusCode.NotFound, wrongSource.StatusCode);
        using var accepted = await browser.SendAsync(Request());
        accepted.EnsureSuccessStatusCode();
        var contacts = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(1, contacts.GetArrayLength());
        Assert.AreEqual(CommerceBackend.TestContactId, contacts[0].GetProperty("id").GetGuid());
        Assert.IsFalse(string.IsNullOrEmpty(contacts[0].GetProperty("token").GetString()));
        Assert.AreEqual(0, host.Backend.Commerce.ChatWrites);
        using var changedAccount = await browser.GetAsync("/__test/signin/bob");
        using var stale = await browser.SendAsync(Request());
        Assert.IsTrue(stale.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);
        using var guest = host.Browser();
        using var guestRequest = new HttpRequestMessage(HttpMethod.Post, $"/messages/private-forward-targets/{CommerceBackend.TestContactId:D}");
        using var denied = await guest.SendAsync(guestRequest);
        Assert.AreEqual(HttpStatusCode.Redirect, denied.StatusCode);
    }
}
