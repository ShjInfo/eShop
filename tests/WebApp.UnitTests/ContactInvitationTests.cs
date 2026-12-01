using System.Net;
using System.Text.RegularExpressions;
using eShop.Chat;

namespace eShop.WebApp.UnitTests;
[TestClass]
public sealed class ContactInvitationTests
{
    [TestMethod]
    public async Task PublicPreviewIsMinimalEncodedNoStoreAndOnlyLoginCarriesInvitation()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var guest=host.Browser();var id=host.Backend.Commerce.InviteId;
        using var page=await guest.GetAsync($"/invite/contact/{id:D}");Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);
        var html=await page.Content.ReadAsStringAsync();Assert.Contains("登录后申请添加",html);Assert.Contains("returnUrl=",html);
        Assert.Contains(id.ToString("D"),html);Assert.DoesNotContain("<script>测试</script>",html);
        Assert.Contains("no-store",page.Headers.CacheControl!.ToString());Assert.Contains("no-referrer",page.Headers.GetValues("Referrer-Policy").Single());Assert.Contains("noindex",page.Headers.GetValues("X-Robots-Tag").Single());
        var script=Regex.Match(html,"<script>([\\s\\S]+)</script>").Groups[1].Value;
        Assert.DoesNotContain("\r",script);
        var hash=Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(script.ReplaceLineEndings("\n"))));
        Assert.Contains("sha256-"+hash,page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.AreEqual(1,host.Backend.Commerce.InviteReads);Assert.AreEqual(0,host.Backend.Commerce.ContactReads);Assert.AreEqual(0,host.Backend.Commerce.ChatWrites);
        using var protectedPage=await guest.GetAsync($"/messages/contacts?invite={id:D}");Assert.AreEqual(HttpStatusCode.Redirect,protectedPage.StatusCode);
        await guest.GetAsync("/__test/signin/alice");using var signedIn=await guest.GetAsync($"/invite/contact/{id:D}");Assert.Contains("核对后申请添加",await signedIn.Content.ReadAsStringAsync());
        using var contacts=await guest.GetAsync($"/messages/contacts?invite={id:D}");Assert.Contains($"data-invite=\"{id:D}\"",await contacts.Content.ReadAsStringAsync());Assert.AreEqual(0,host.Backend.Commerce.ChatWrites);
        host.Backend.Commerce.InviteExpired=true;using var expired=await guest.GetAsync($"/invite/contact/{id:D}");Assert.AreEqual(HttpStatusCode.NotFound,expired.StatusCode);var closed=await expired.Content.ReadAsStringAsync();Assert.DoesNotContain("data-apply href",closed);Assert.DoesNotContain("邀请人",closed);
    }
    [TestMethod]
    public void UrlRecognitionExtractsOnlyThePlatformCapabilityWithoutFetchingTheUrl()
    {
        var id=Guid.NewGuid();var code="jsh-contact:"+id.ToString("D");
        foreach(var value in new[]{code,ContactInvitations.Link("https://jieshanghui.cn",id),ContactInvitations.Link("https://jieshanghui.cn",id,true),ContactInvitations.Link("http://localhost:5045",id)}){
            Assert.IsTrue(ContactInvitations.TryCode(value,out var normalized));Assert.AreEqual(code,normalized);
        }
        foreach(var value in new[]{"javascript:alert(1)","https://host/invite/contact/"+id+"?redirect=evil","https://user:password@host/invite/contact/"+id,"http://host/invite/contact/"+id,"https://host/messages/contacts/"+id,"jsh-contact:"+Guid.Empty})Assert.IsFalse(ContactInvitations.TryCode(value,out _),value);
    }
}
