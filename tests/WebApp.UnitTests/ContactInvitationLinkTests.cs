using eShop.Chat;
using eShop.WebApp.Services.Commerce;
using Microsoft.Extensions.Configuration;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ContactInvitationLinkTests
{
    private static readonly Guid Id=Guid.NewGuid();
    private static ContactCode Card(string? url=null)=>new("jsh-contact:"+Id.ToString("D"),"测试名片",DateTime.UtcNow.AddMinutes(15)){InviteUrl=url};
    private static IConfiguration Config(string? origin=null)=>new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string,string?>{{"PublicSite:BaseUrl",origin}}).Build();

    [TestMethod]
    public void LocalPreviewSharesTheSameCardThroughTheBackendPublicSite()
    {
        var url=ContactInvitations.Link("https://jieshanghui.cn",Id,true);
        var links=WebContactInvitationLinks.Create(Config(),new Uri("https://localhost:7298"),Card(url));
        Assert.AreEqual(url,links.Share);
        Assert.AreEqual("https://localhost:7298/invite/contact/"+Id.ToString("D"),links.Preview);
    }

    [TestMethod]
    public void ConfiguredWebSiteAndPublicRequestOriginsKeepTheirOwnWebLanding()
    {
        var card=Card(ContactInvitations.Link("https://jieshanghui.cn",Id,true));
        foreach(var configured in new string?[]{null,"https://web.example.test"}){
            var links=WebContactInvitationLinks.Create(Config(configured),new Uri("https://shop.example.test"),card);
            var expected=ContactInvitations.Link(configured??"https://shop.example.test",Id);
            Assert.AreEqual(expected,links.Share);Assert.AreEqual(expected,links.Preview);
        }
    }

    [TestMethod]
    public void AnInvalidOrDifferentCapabilityCannotBecomeTheSharedPublicLink()
    {
        foreach(var bad in new[]{"http://host/invite/contact/"+Id,"https://host/invite/contact/"+Guid.NewGuid(),
            "https://user:pass@host/invite/contact/"+Id,"https://host/invite/contact/"+Id+"?next=elsewhere"}){
            var links=WebContactInvitationLinks.Create(Config(),new Uri("https://localhost:7298"),Card(bad));
            Assert.AreEqual(links.Preview,links.Share);
        }
    }
}
