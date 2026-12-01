using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using eShop.Chat;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ContactFlowTests
{
    [TestMethod]
    public async Task ShopConsultationOnlyPreviewsAndExplicitRequestRequiresCsrfOwnerAndOriginalAccount()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        await browser.GetAsync("/__test/signin/alice");await browser.SelectAsync("browse","10");
        using var page=await browser.GetAsync("/messages/contact/shop/10?product=7");page.EnsureSuccessStatusCode();
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("data-shop-contact",html);Assert.Contains("返回商品",html);Assert.DoesNotContain("data-private-chat",html);
        Assert.AreEqual(0,host.Backend.Commerce.ShopContactWrites);Assert.AreEqual(0,host.Backend.Commerce.ChatWrites);
        var token=Regex.Match(html,"data-contacts data-token=\"([^\"]+)\"").Groups[1].Value;
        var csrf=Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.IsFalse(string.IsNullOrEmpty(token));
        HttpRequestMessage Request(bool anti=true,Guid? owner=null){var request=new HttpRequestMessage(HttpMethod.Post,"https://web.test/messages/contact-command/shop-request"){Content=JsonContent.Create(new{shop=10,ownerPerson=owner??host.Backend.Commerce.ContactOwner})};request.Headers.Add("X-Chat-Token",token);if(anti)request.Headers.Add("RequestVerificationToken",csrf);return request;}
        using var missing=await browser.SendAsync(Request(false));Assert.AreEqual(HttpStatusCode.BadRequest,missing.StatusCode);
        using var changedOwner=await browser.SendAsync(Request(owner:Guid.NewGuid()));Assert.AreEqual(HttpStatusCode.Conflict,changedOwner.StatusCode);
        Assert.AreEqual(0,host.Backend.Commerce.ShopContactWrites);
        using var sent=await browser.SendAsync(Request());sent.EnsureSuccessStatusCode();Assert.AreEqual("Pending",(await sent.Content.ReadFromJsonAsync<ContactEntry>())!.State);
        Assert.AreEqual(10,(await browser.ContextAsync()).BrowseShop?.Id);
        host.Backend.Commerce.ShopContact=new(CommerceBackend.TestContactId,"店主",false,"Accepted");
        using var acceptedPage=await browser.GetAsync("/messages/contact/shop/10?product=7");
        var accepted=WebUtility.HtmlDecode(await acceptedPage.Content.ReadAsStringAsync());
        Assert.Contains("data-private-chat",accepted);Assert.Contains("data-consultation=",accepted);Assert.Contains("href=\"/store/10/product/7\"",accepted);
        await browser.GetAsync("/__test/signin/bob");using var stale=await browser.SendAsync(Request());
        Assert.IsTrue(stale.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);Assert.AreEqual(1,host.Backend.Commerce.ShopContactWrites);
        using var guest=host.Browser();using var auth=await guest.GetAsync("/messages/contact/shop/10?product=7");Assert.AreEqual(HttpStatusCode.Redirect,auth.StatusCode);
    }
}
