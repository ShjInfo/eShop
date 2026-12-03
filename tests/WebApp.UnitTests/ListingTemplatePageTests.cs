using System.Net;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Commerce;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ListingTemplatePageTests
{
    [TestMethod]
    public async Task OwnerSelectsTemplateSavesAndReopensTheSameDraft()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        const string page="/operations/listing-templates?template=S11";
        using var selected=await browser.GetAsync(page);
        Assert.AreEqual(HttpStatusCode.OK,selected.StatusCode);
        var html=WebUtility.HtmlDecode(await selected.Content.ReadAsStringAsync());
        Assert.Contains("仓库引荐",html);
        Assert.Contains("基础引荐费",html);
        Assert.Contains("成交佣金",html);
        string Field(string name)
        {
            var value=Regex.Match(html,$"name=\"{name}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
            Assert.IsFalse(string.IsNullOrWhiteSpace(value),name);
            return value;
        }
        var form=new Dictionary<string,string>
        {
            ["_handler"]=Field("_handler"),
            ["__RequestVerificationToken"]=Field("__RequestVerificationToken"),
            ["Token"]=Field("Token"),
            ["Title"]="A warehouse introduction",
            ["Field.base_fee"]="100",
            ["Field.result_fee"]="900"
        };

        using(var scope=host.App.Services.CreateScope())
        {
            var original=form["Token"];
            form["Token"]=scope.ServiceProvider.GetRequiredService<WebStoreForms>()
                .Protect(new("alice",20,"其他店"),"listing-template-S11",product:1,order:Guid.NewGuid());
            using var rejected=await Post();
            Assert.Contains("账号或店铺已切换",WebUtility.HtmlDecode(await rejected.Content.ReadAsStringAsync()));
            Assert.IsNull(host.Backend.ListingSave);
            form["Token"]=original;
        }

        using var posted=await Post();
        Assert.AreEqual(HttpStatusCode.Redirect,posted.StatusCode,await posted.Content.ReadAsStringAsync());
        var draft=host.Backend.ListingSave!;
        Assert.AreEqual("S11",draft.TemplateCode);
        Assert.AreEqual("100",draft.Fields["base_fee"]);
        Assert.AreEqual("900",draft.Fields["result_fee"]);
        var location=posted.Headers.Location!.ToString();
        using var reopened=await browser.GetAsync(location);
        Assert.AreEqual(HttpStatusCode.OK,reopened.StatusCode);
        Assert.Contains(draft.Title,await reopened.Content.ReadAsStringAsync());

        Task<HttpResponseMessage> Post()=>browser.SendAsync(new(HttpMethod.Post,"https://web.test"+page){Content=new FormUrlEncodedContent(form)});
    }
}
