using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using eShop.Chat;
namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ChatTests
{
    [TestMethod]
    public async Task ShopContactOpensChatAndEveryWriteChecksCsrfAndCapturedAccount()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");Assert.AreEqual(HttpStatusCode.Redirect,login.StatusCode);
        using var entered=await browser.SelectAsync("browse","10");
        using var page=await browser.GetAsync("/messages/chat/"+CommerceBackend.TestChatId+"?product=7");page.EnsureSuccessStatusCode();var html=await page.Content.ReadAsStringAsync();
        Assert.Contains("data-product=\"7\"",html);
        Assert.Contains("href=\"/store/10/product/7\"",html);
        Assert.AreEqual(10,(await browser.ContextAsync()).BrowseShop?.Id);
        string Attribute(string name)=>WebUtility.HtmlDecode(Regex.Match(html,name+"=\"([^\"]+)\"").Groups[1].Value);
        var token=Attribute("data-token");Assert.IsFalse(string.IsNullOrEmpty(token));
        var csrf=Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;Assert.IsFalse(string.IsNullOrEmpty(csrf));
        HttpRequestMessage Write(bool anti=true){var request=new HttpRequestMessage(HttpMethod.Post,"https://web.test/messages/chat-api/"+CommerceBackend.TestChatId+"/send"){Content=JsonContent.Create(new ChatSend(Guid.NewGuid(),"消息"))};request.Headers.Add("X-Chat-Token",token);if(anti)request.Headers.Add("RequestVerificationToken",WebUtility.HtmlDecode(csrf));return request;}
        using var rejected=await browser.SendAsync(Write(false));Assert.AreEqual(HttpStatusCode.BadRequest,rejected.StatusCode);Assert.AreEqual(0,host.Backend.Commerce.ChatWrites);
        using var sent=await browser.SendAsync(Write());sent.EnsureSuccessStatusCode();Assert.AreEqual(1,host.Backend.Commerce.ChatWrites);
        using var secondLogin=await browser.GetAsync("/__test/signin/bob");Assert.AreEqual(HttpStatusCode.Redirect,secondLogin.StatusCode);
        using var stale=await browser.SendAsync(Write());Assert.IsTrue(stale.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);Assert.AreEqual(1,host.Backend.Commerce.ChatWrites);
        var staleRead=new HttpRequestMessage(HttpMethod.Get,"https://web.test/messages/chat-api/"+CommerceBackend.TestChatId+"/state");staleRead.Headers.Add("X-Chat-Token",token);
        using var read=await browser.SendAsync(staleRead);Assert.AreEqual(HttpStatusCode.Conflict,read.StatusCode);
    }
}
