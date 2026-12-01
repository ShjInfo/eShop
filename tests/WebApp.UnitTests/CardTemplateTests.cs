using System.Net;
using System.Net.Http.Json;
using eShop.ShopCards;
namespace eShop.WebApp.UnitTests;
[TestClass]
public sealed class CardTemplateTests
{
    [TestMethod]
    public async Task TemplateFormsBindActorScopeVersionAndCsrfForOwnerAndCaptain()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        async Task<Dictionary<string,string>> Fields(string page,string action){
            using var response=await browser.GetAsync(page);var html=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            var form=System.Text.RegularExpressions.Regex.Matches(html,"<form\\b[^>]*>.*?</form>",System.Text.RegularExpressions.RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains($"action=\"{action}\""));
            var result=new Dictionary<string,string>();foreach(var key in new[]{"Token","__RequestVerificationToken","DistrictId"}){
                var match=System.Text.RegularExpressions.Regex.Match(form,"name=\""+key+"\"[^>]*value=\"([^\"]*)\"");if(match.Success)result[key]=match.Groups[1].Value;
            }return result;
        }
        Task<HttpResponseMessage> Post(string path,Dictionary<string,string> values)=>browser.SendAsync(new(HttpMethod.Post,"https://web.test"+path){Content=new FormUrlEncodedContent(values)});
        using var login=await browser.GetAsync("/__test/signin/alice");using var select=await browser.SelectAsync("operations","10");
        var owner=await Fields("/operations/card-template","/operations/card-template/save");owner["TemplateId"]="autumn";
        using var noCsrf=await Post("/operations/card-template/save",new());Assert.AreEqual(HttpStatusCode.BadRequest,noCsrf.StatusCode);
        using var saved=await Post("/operations/card-template/save",owner);Assert.AreEqual(HttpStatusCode.Redirect,saved.StatusCode);
        Assert.AreEqual("autumn",host.Backend.Commerce.CardStyle.TemplateId);
        using var stale=await Post("/operations/card-template/save",owner);Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        using var captain=await browser.GetAsync("/__test/signin/captain");
        var theme=await Fields("/maintenance/map-promotion-policy","/maintenance/card-theme/save");theme["Action"]="save";theme["TemplateId"]="festival-red";theme["StartsAt"]="2026-12-01T08:00";theme["EndsAt"]="2026-12-03T20:00";
        using var arranged=await Post("/maintenance/card-theme/save",theme);Assert.AreEqual(HttpStatusCode.Redirect,arranged.StatusCode);
        Assert.AreEqual(TimeSpan.FromHours(8),host.Backend.Commerce.CardTheme!.StartsAt.Offset);
        using var old=await Post("/maintenance/card-theme/save",theme);Assert.AreEqual(HttpStatusCode.Conflict,old.StatusCode);
        using var other=await browser.GetAsync("/__test/signin/bob");
        using var denied=await Post("/maintenance/card-theme/save",theme);Assert.AreEqual(HttpStatusCode.BadRequest,denied.StatusCode); // Previous account's CSRF token is rejected before the command.
        Assert.AreEqual("festival-red",host.Backend.Commerce.CardTheme!.TemplateId);
    }
    [TestMethod]
    public async Task PublicTemplateLibraryAndMapCatalogUseTheSamePlatformTemplates()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var page=await browser.GetAsync("/card-templates");Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        foreach(var template in ShopCardTemplates.All)Assert.Contains(template.Name,html);
        using var catalog=await browser.GetAsync("/map/templates");Assert.AreEqual(HttpStatusCode.OK,catalog.StatusCode);
        var templates=await catalog.Content.ReadFromJsonAsync<ShopCardTemplate[]>();Assert.HasCount(14,templates!);
        Assert.HasCount(7,templates!.Where(t=>t.Artwork is not null));
        Assert.HasCount(7,templates.Where(t=>t.Artwork is null));
        Assert.IsTrue(templates.Where(t=>t.Artwork is not null).All(t=>t.Id.StartsWith("art-")&&html.Contains(t.Artwork!)));
        using var contact=await browser.GetAsync("/map/shops/10/card");Assert.AreEqual(HttpStatusCode.OK,contact.StatusCode);
    }
}
