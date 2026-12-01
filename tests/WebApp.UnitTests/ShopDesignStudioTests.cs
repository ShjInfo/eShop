using System.Net;
using System.Text.RegularExpressions;
namespace eShop.WebApp.UnitTests;
[TestClass]
public sealed class ShopDesignStudioTests
{
    [TestMethod]
    public async Task AssistantsStayWithTheirImageAndBindTheSceneAndProduct()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/alice");
        async Task<string> Html(string path){using var response=await browser.GetAsync(path);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());}
        var operations=await Html("/operations");Assert.DoesNotContain("shop-context-bar",operations);Assert.DoesNotContain("href=\"/operations/ai-design",operations);
        using var legacy=await browser.GetAsync("/operations/ai-design?kind=product&product=7");Assert.AreEqual(HttpStatusCode.Redirect,legacy.StatusCode);Assert.Contains("/operations/products?product=7",legacy.Headers.Location!.ToString());
        var html=await Html("/operations/products?product=7");Assert.Contains(">AI</button>",html);Assert.DoesNotContain("shop-context-bar",html);Assert.DoesNotContain("select name=\"Kind\"",html);
        var generate=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains("action=\"/operations/ai-design/generate\""));
        var fields=new Dictionary<string,string>{{"Kind","product"},{"ProductId","8"},{"Brief","改善光线"},{"Consent","true"}};
        foreach(var key in new[]{"Token","__RequestVerificationToken"})fields[key]=Regex.Match(generate,"name=\""+key+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        using var tampered=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/operations/ai-design/generate"){Content=new FormUrlEncodedContent(fields)});Assert.AreEqual(HttpStatusCode.BadRequest,tampered.StatusCode);Assert.HasCount(0,host.Backend.Commerce.DesignDrafts);
        host.Backend.Commerce.DesignDrafts.Add(new(Guid.NewGuid(),"logo",0,"另一个图片场景","Ready",null,DateTimeOffset.UtcNow,"synthetic","test",0.1m,0.1m,1,"test","hash"));
        html=await Html("/operations/products?product=7");Assert.DoesNotContain("另一个图片场景",html);
        var storefront=await Html("/operations/storefront");Assert.Contains("data-design-kind=\"logo\"",storefront);Assert.Contains("data-design-kind=\"leaflet\"",storefront);
        var outside=Regex.Replace(storefront,"<dialog\\b.*?</dialog>","",RegexOptions.Singleline);Assert.DoesNotContain("参考费用",outside);Assert.DoesNotContain("synthetic",outside);
        var promotion=await Html("/operations/map-promotion?product=7");Assert.Contains("data-design-kind=\"promotion\"",promotion);Assert.DoesNotContain("shop-context-bar",promotion);
    }

    [TestMethod]
    public async Task ImageUploadsUseCurrentOwnerAndKeepUnrelatedStorefrontFacts()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/alice");
        async Task<Dictionary<string,string>> Fields(string page,string kind){using var response=await browser.GetAsync(page);var html=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());var form=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains("action=\"/operations/media/upload\"")&&f.Contains($"name=\"Kind\" value=\"{kind}\""));var result=new Dictionary<string,string>{{"Kind",kind}};foreach(var key in new[]{"Token","__RequestVerificationToken"})result[key]=Regex.Match(form,"name=\""+key+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;return result;}
        async Task<HttpResponseMessage> Upload(Dictionary<string,string> fields){var body=new MultipartFormDataContent();foreach(var field in fields)body.Add(new StringContent(field.Value),field.Key);var file=new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jB1sAAAAASUVORK5CYII="));file.Headers.ContentType=new("image/png");body.Add(file,"Image","photo.png");return await browser.SendAsync(new(HttpMethod.Post,"https://web.test/operations/media/upload"){Content=body});}
        using var noCsrf=await Upload(new(){{"Kind","product"}});Assert.AreEqual(HttpStatusCode.BadRequest,noCsrf.StatusCode);
        var product=await Fields("/operations/products?product=7","product");using var saved=await Upload(product);Assert.AreEqual(HttpStatusCode.Redirect,saved.StatusCode);Assert.HasCount(1,host.Backend.Commerce.UploadedProductImages);
        var logo=await Fields("/operations/storefront","logo");using var changed=await Upload(logo);Assert.AreEqual(HttpStatusCode.Redirect,changed.StatusCode);Assert.IsNotNull(host.Backend.Commerce.Storefront.LogoKey);Assert.IsNull(host.Backend.Commerce.Storefront.CoverKey);Assert.AreEqual("本店公告",host.Backend.Commerce.Storefront.Announcement);
        using var stale=await Upload(logo);Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        using var bob=await browser.GetAsync("/__test/signin/bob");using var denied=await Upload(product);Assert.IsFalse(denied.IsSuccessStatusCode);Assert.HasCount(1,host.Backend.Commerce.UploadedProductImages);
    }
    [TestMethod]
    public async Task OwnerDesignFlowRequiresCsrfConsentAndIndependentPublishConfirmationThenRestores()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/alice");
        async Task<Dictionary<string,string>> Fields(string action){
            using var page=await browser.GetAsync("/operations/products?product=7");Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);
            var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
            var form=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains($"action=\"{action}\""));
            var fields=new Dictionary<string,string>();foreach(var key in new[]{"Token","__RequestVerificationToken","Kind","ProductId"}){var m=Regex.Match(form,"name=\""+key+"\"[^>]*value=\"([^\"]*)\"");if(m.Success)fields[key]=m.Groups[1].Value;}return fields;
        }
        Task<HttpResponseMessage> Post(string action,Dictionary<string,string> fields)=>browser.SendAsync(new(HttpMethod.Post,"https://web.test"+action){Content=new FormUrlEncodedContent(fields)});
        using var missingCsrf=await Post("/operations/ai-design/generate",new());Assert.AreEqual(HttpStatusCode.BadRequest,missingCsrf.StatusCode);
        var generate=await Fields("/operations/ai-design/generate");generate["Kind"]="product";generate["ProductId"]="7";generate["Brief"]="保留真实包装，改善光线";
        using var noConsent=await Post("/operations/ai-design/generate",generate);Assert.AreEqual(HttpStatusCode.BadRequest,noConsent.StatusCode);
        generate["Consent"]="true";using var queued=await Post("/operations/ai-design/generate",generate);Assert.AreEqual(HttpStatusCode.Redirect,queued.StatusCode);
        using var replay=await Post("/operations/ai-design/generate",generate);Assert.AreEqual(HttpStatusCode.Redirect,replay.StatusCode);Assert.HasCount(1,host.Backend.Commerce.DesignDrafts);
        Assert.IsNull(host.Backend.Commerce.DesignTarget);
        var publish=await Fields("/operations/ai-design/publish");using var noConfirm=await Post("/operations/ai-design/publish",publish);Assert.AreEqual(HttpStatusCode.BadRequest,noConfirm.StatusCode);
        publish["Confirmed"]="true";using var confirmed=await Post("/operations/ai-design/publish",publish);Assert.AreEqual(HttpStatusCode.Redirect,confirmed.StatusCode);Assert.IsNotNull(host.Backend.Commerce.DesignTarget?.ImageId);
        var restore=await Fields("/operations/ai-design/restore");restore["Confirmed"]="true";using var original=await Post("/operations/ai-design/restore",restore);Assert.AreEqual(HttpStatusCode.Redirect,original.StatusCode);Assert.IsNull(host.Backend.Commerce.DesignTarget!.ImageId);
        using var bob=await browser.GetAsync("/__test/signin/bob");using var privateImage=await browser.GetAsync($"/operations/ai-design/image/10/{host.Backend.Commerce.DesignDrafts.Single().Id}");Assert.AreEqual(HttpStatusCode.Forbidden,privateImage.StatusCode);
    }
    [TestMethod]
    public async Task UnconfiguredImageServiceIsExplainedAndDoesNotPretendToGenerate()
    {
        await using var host=await WorkspaceTestHost.StartAsync();host.Backend.Commerce.DesignAvailable=false;using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/alice");
        using var page=await browser.GetAsync("/operations/storefront?design=logo");var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());Assert.Contains("平台尚未开通图像服务",html);Assert.Contains("disabled",html);Assert.Contains("不执行店铺扣费",html);Assert.HasCount(0,host.Backend.Commerce.DesignDrafts);
    }
}
