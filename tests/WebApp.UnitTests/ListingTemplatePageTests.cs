using System.Net;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Commerce;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ListingTemplatePageTests
{
    [TestMethod]
    public async Task ListingLibraryEditorShowsDraftControlsOnlyToPlatformAdministrators()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var admin=host.Browser();
        using var adminLogin=await admin.GetAsync("/__test/signin/admin");
        const string path="/maintenance/listing-library/G08/2";
        using var page=await admin.GetAsync(path);
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);
        Assert.Contains("每盘净份量",html);
        Assert.Contains("保存模板字段",html);
        Assert.Contains("添加示例图",html);
        Assert.Contains("提交审核",html);
        Assert.DoesNotContain("审核并开放模板",html);
        using var owner=host.Browser();
        using var ownerLogin=await owner.GetAsync("/__test/signin/alice");
        using var denied=await owner.GetAsync(path);
        Assert.DoesNotContain("每盘净份量",WebUtility.HtmlDecode(await denied.Content.ReadAsStringAsync()));
    }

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
        Assert.Contains("做什么",html);
        Assert.Contains("怎么算",html);
        Assert.Contains("怎么验收",html);
        Assert.Contains("正式签约凭据，经平台独立复核",html);
        Assert.DoesNotContain("name=\"Field.evidence_deal\"",html);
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
            ["Field.result_fee"]="900",
            ["Field.evidence_introduction"]="双方在订单内确认"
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
        Assert.AreEqual("双方在订单内确认",draft.Fields["evidence_introduction"]);
        var location=posted.Headers.Location!.ToString();
        using var reopened=await browser.GetAsync(location);
        Assert.AreEqual(HttpStatusCode.OK,reopened.StatusCode);
        var reopenedHtml=WebUtility.HtmlDecode(await reopened.Content.ReadAsStringAsync());
        var previewPath=Regex.Match(reopenedHtml,"href=\"(/operations/service-agreements/preview/[^\"]+)\"").Groups[1].Value;
        Assert.IsFalse(string.IsNullOrWhiteSpace(previewPath));
        var cardPath=Regex.Match(reopenedHtml,"href=\"(/operations/listing-preview/[^\"]+)\"").Groups[1].Value;
        Assert.IsFalse(string.IsNullOrWhiteSpace(cardPath));
        using var card=await browser.GetAsync(cardPath);
        var cardHtml=WebUtility.HtmlDecode(await card.Content.ReadAsStringAsync());
        var imagePath=$"/operations/listing-photos/draft/{draftId()}/{WorkspaceBackend.ListingSampleKey:D}";
        Assert.Contains($"class=\"listing-editor-cover\" src=\"{imagePath}\"",reopenedHtml);
        Assert.Contains(imagePath,cardHtml);
        Assert.Contains("基础引荐费 · ¥100",cardHtml);
        Assert.DoesNotContain("成交佣金 · ¥900",cardHtml);
        using var details=await browser.GetAsync(cardPath+"?detail=true");
        var detailHtml=WebUtility.HtmlDecode(await details.Content.ReadAsStringAsync());
        Assert.Contains(imagePath,detailHtml);
        Assert.Contains("成交佣金 · ¥900",detailHtml);
        Assert.DoesNotContain("正式签约凭据，经平台独立复核",detailHtml);
        using var preview=await browser.GetAsync(previewPath);
        Assert.AreEqual(HttpStatusCode.OK,preview.StatusCode);
        Assert.IsTrue(preview.Headers.CacheControl?.NoStore);
        var previewHtml=WebUtility.HtmlDecode(await preview.Content.ReadAsStringAsync());
        Assert.Contains(draft.Title+" · 服务约定草稿",previewHtml);
        Assert.Contains("商家预览 · 仅本店店主可见",previewHtml);
        Assert.Contains("成交佣金　900",previewHtml);
        Assert.Contains("凭据　双方在订单内确认",previewHtml);
        Assert.Contains("版本　草稿 1 / 补充条款 0",previewHtml);
        Assert.Contains("签署前待核对",previewHtml);
        var copyText=Regex.Match(previewHtml,"<textarea[^>]*aria-label=\"服务约定文本\"[^>]*>(.*?)</textarea>",RegexOptions.Singleline).Groups[1].Value.TrimStart('\r','\n');
        var printText=Regex.Match(previewHtml,"<pre[^>]*data-agreement-text[^>]*>(.*?)</pre>",RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("补充条款",copyText);
        Assert.AreEqual(copyText,printText);
        Assert.Contains($"href=\"{previewPath}#acceptance\"",previewHtml);
        Assert.DoesNotContain("保存服务约定草稿",previewHtml);
        Assert.DoesNotContain("开始模拟签署",previewHtml);

        using var otherBrowser=host.Browser();
        using var otherLogin=await otherBrowser.GetAsync("/__test/signin/bob");
        using var forbidden=await otherBrowser.GetAsync(previewPath);
        Assert.AreEqual(HttpStatusCode.Forbidden,forbidden.StatusCode);
        Assert.DoesNotContain(draft.Title,await forbidden.Content.ReadAsStringAsync());
        using var forbiddenCard=await otherBrowser.GetAsync(cardPath);
        Assert.DoesNotContain(draft.Title,WebUtility.HtmlDecode(await forbiddenCard.Content.ReadAsStringAsync()));

        string draftId()=>cardPath.Split('/').Last();
        Task<HttpResponseMessage> Post()=>browser.SendAsync(new(HttpMethod.Post,"https://web.test"+page){Content=new FormUrlEncodedContent(form)});
    }

    [TestMethod]
    public async Task FoodTemplateOffersADraftAndGalleryWithPerPlatePricing()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var response=await browser.GetAsync("/operations/listing-templates?template=G08");
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var page=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("<optgroup label=\"餐饮菜品\"",page);
        Assert.Contains("仅供准备商品草稿，暂未开放线上下单",page);
        Assert.Contains("每盘售价",page);
        Assert.Contains("每盘份量",page);
        Assert.Contains("已知过敏原",page);
        Assert.Contains("/operations/listing-extras/template/G08/gallery",page);
        Assert.Contains("保存草稿",page);
        Assert.DoesNotContain("编辑本店服务协议模板",page);
    }

    [TestMethod]
    public async Task RentalTemplateMakesItsDraftOnlyStatusAndSeparateDepositClear()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var response=await browser.GetAsync("/operations/listing-templates?template=S25");
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var page=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("礼艺、影像与设备租用",page);
        Assert.Contains("仅供准备服务约定，暂未开放线上办理",page);
        Assert.Contains("拟办理方式",page);
        Assert.Contains("name=\"Field.rental_fee\"",page);
        Assert.Contains("name=\"Field.deposit\"",page);
        Assert.Contains("按编号核对实物和归还状态",page);
        Assert.Contains("保存服务约定草稿",page);

        using var unconfigured=await browser.GetAsync("/demo/rentals/audio");
        Assert.AreEqual(HttpStatusCode.NotFound,unconfigured.StatusCode);
        Assert.DoesNotContain("查看并模拟确认租赁约定",await unconfigured.Content.ReadAsStringAsync());
    }
}
