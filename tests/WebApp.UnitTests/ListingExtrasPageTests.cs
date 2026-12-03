using System.Net;
using System.Text.RegularExpressions;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class ListingExtrasPageTests
{
    [TestMethod]
    public async Task OwnerCanOpenTemplateExtrasUploadPhotoAndSaveCustomAgreement()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        const string extras="/operations/listing-extras/template/S11";
        using var template=await browser.GetAsync("/operations/listing-templates?template=S11");
        var links=WebUtility.HtmlDecode(await template.Content.ReadAsStringAsync());
        Assert.Contains(extras+"/gallery",links);
        Assert.Contains(extras+"/agreement",links);

        using var gallery=await browser.GetAsync(extras+"/gallery");
        var galleryForm=await Form(gallery,extras+"/save/upload");
        using var content=new MultipartFormDataContent
        {
            {new StringContent(galleryForm.Token),"Token"},
            {new StringContent(galleryForm.Anti),"__RequestVerificationToken"},
            {new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+pX8sAAAAASUVORK5CYII=")), "Image","warehouse.png"}
        };
        using var uploaded=await browser.SendAsync(new(HttpMethod.Post,"https://web.test"+extras+"/save/upload"){Content=content});
        Assert.AreEqual(HttpStatusCode.Redirect,uploaded.StatusCode);
        Assert.HasCount(1,host.Backend.ListingPhotos.Images);
        using var reopened=await browser.GetAsync(uploaded.Headers.Location!.ToString());
        var markup=WebUtility.HtmlDecode(await reopened.Content.ReadAsStringAsync());
        Assert.Contains("保存图集",markup);
        Assert.Contains(host.Backend.ListingPhotos.Images[0].ImageKey.ToString("D"),markup);

        using var agreement=await browser.GetAsync(extras+"/agreement");
        var agreementForm=await Form(agreement,extras+"/save/agreement");
        using var changed=await browser.SendAsync(new(HttpMethod.Post,"https://web.test"+extras+"/save/agreement")
        {
            Content=new FormUrlEncodedContent(new Dictionary<string,string>{
                ["Token"]=agreementForm.Token,["__RequestVerificationToken"]=agreementForm.Anti,
                ["Title"]="本店仓库引荐服务协议",["Body"]="服务范围及验收方式由本店填写。"
            })
        });
        Assert.AreEqual(HttpStatusCode.Redirect,changed.StatusCode);
        Assert.AreEqual("本店仓库引荐服务协议",host.Backend.ListingAgreement.Title);
        using var revised=await browser.GetAsync(changed.Headers.Location!.ToString());
        var page=WebUtility.HtmlDecode(await revised.Content.ReadAsStringAsync());
        Assert.Contains(host.Backend.ListingAgreement.Body,page);
        Assert.Contains("平台交易规则",page);
    }

    [TestMethod]
    public async Task OwnerCanChooseASampleWithoutAutomaticallyChangingTheGallery()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        const string gallery="/operations/listing-extras/template/S11/gallery";
        const string action="/operations/listing-extras/template/S11/save/sample";
        using var shown=await browser.GetAsync(gallery);
        var html=WebUtility.HtmlDecode(await shown.Content.ReadAsStringAsync());
        Assert.Contains("模板示例图",html);
        Assert.Contains("/images/demo-housing-referral.png",html);
        Assert.IsEmpty(host.Backend.ListingPhotos.Images);
        var selection=await Form(shown,action);
        using var added=await browser.SendAsync(new(HttpMethod.Post,"https://web.test"+action)
        {
            Content=new FormUrlEncodedContent(new Dictionary<string,string>
            {
                ["Token"]=selection.Token,["__RequestVerificationToken"]=selection.Anti
            })
        });
        Assert.AreEqual(HttpStatusCode.Redirect,added.StatusCode);
        Assert.AreEqual(WorkspaceBackend.ListingSampleKey,host.Backend.ListingPhotos.Images.Single().ImageKey);
        using var reopened=await browser.GetAsync(added.Headers.Location!.ToString());
        var updated=WebUtility.HtmlDecode(await reopened.Content.ReadAsStringAsync());
        Assert.Contains("已添加",updated);
        Assert.Contains("保存图集",updated);
        Assert.DoesNotContain("添加到图集",updated);
    }

    private static async Task<(string Token,string Anti)> Form(HttpResponseMessage response,string action)
    {
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var html=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        var form=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline)
            .Select(x=>x.Value).Single(x=>x.Contains($"action=\"{action}\"",StringComparison.Ordinal));
        string Field(string name)=>Regex.Match(form,$"name=\"{name}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        return (Field("Token"),Field("__RequestVerificationToken"));
    }
}
