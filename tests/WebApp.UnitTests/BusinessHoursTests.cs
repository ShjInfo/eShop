using System.Net;
using eShop.WebApp.Services.Commerce;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class BusinessHoursTests
{
    [TestMethod]
    public async Task StructuredEditorAcceptsFullYearOfDateExceptions()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var select=await browser.SelectAsync("operations","10");
        using var antiResponse=await browser.GetAsync("/__test/token");
        var anti=System.Text.Json.JsonSerializer.Deserialize<string>(await antiResponse.Content.ReadAsStringAsync())!;
        using var scope=host.App.Services.CreateScope();
        var token=scope.ServiceProvider.GetRequiredService<WebStoreForms>().Protect(new("alice",10,"本店"),"business-hours");
        var fields=new List<KeyValuePair<string,string>>{new("Token",token),new("__RequestVerificationToken",anti),
            new("EditorVersion","2"),new("TimeZoneId","Asia/Shanghai")};
        fields.AddRange(Enumerable.Range(0,7).Select(day=>new KeyValuePair<string,string>($"Day{day}.Mode","closed")));
        for(var day=0;day<366;day++)
        {
            fields.Add(new("ExceptionRows",day.ToString()));
            fields.Add(new($"Exception{day}.Date",new DateOnly(2026,1,1).AddDays(day).ToString("yyyy-MM-dd")));
            fields.Add(new($"Exception{day}.Mode","closed"));
        }
        using var response=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/operations/business-hours/save"){Content=new FormUrlEncodedContent(fields)});
        Assert.AreEqual(HttpStatusCode.Redirect,response.StatusCode,await response.Content.ReadAsStringAsync());
        Assert.AreEqual(366,host.Backend.Commerce.BusinessHours.Exceptions.Length);
    }
    [TestMethod]
    public async Task OwnerEditsCurrentShopHoursThroughServerForm()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var select=await browser.SelectAsync("operations","10");
        using var page=await browser.GetAsync("/operations/business-hours");
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("指定日期例外",html);
        Assert.Contains("春风便利店",html);
        var form=System.Text.RegularExpressions.Regex.Matches(html,"<form\\b[^>]*>.*?</form>",System.Text.RegularExpressions.RegexOptions.Singleline)
            .Select(match=>match.Value).Single(value=>value.Contains("action=\"/operations/business-hours/save\""));
        string Field(string name)=>System.Text.RegularExpressions.Regex.Match(form,"name=\""+name+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        Assert.Contains("type=\"time\"",html);
        Assert.Contains("type=\"date\"",html);
        Assert.DoesNotContain("<textarea",html);
        var fields=new List<KeyValuePair<string,string>>{new("Token",Field("Token")),new("__RequestVerificationToken",Field("__RequestVerificationToken")),
            new("EditorVersion","2"),new("Enabled","true"),new("TimeZoneId","Asia/Shanghai"),
            new("Day1.Start","09:00"),new("Day1.End","12:00"),new("Day1.Start","13:00"),new("Day1.End","18:00"),
            new("ExceptionRows","0"),new("Exception0.Date","2026-12-01"),new("Exception0.Mode","closed")};
        fields.AddRange(Enumerable.Range(0,7).Select(day=>new KeyValuePair<string,string>($"Day{day}.Mode",day==1?"periods":day==6?"all-day":"closed")));
        using var saved=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/operations/business-hours/save"){Content=new FormUrlEncodedContent(fields)});
        Assert.AreEqual(HttpStatusCode.Redirect,saved.StatusCode,await saved.Content.ReadAsStringAsync());
        Assert.IsTrue(host.Backend.Commerce.BusinessHours.Enabled);
        Assert.AreEqual(2,host.Backend.Commerce.BusinessHours.Weekly[1].Periods.Length);
        Assert.AreEqual(0,host.Backend.Commerce.BusinessHours.Exceptions[0].Periods.Length);
        Assert.AreEqual(new WebBusinessPeriod("00:00","24:00"),host.Backend.Commerce.BusinessHours.Weekly[6].Periods.Single());
        Assert.AreEqual(1L,host.Backend.Commerce.BusinessHours.Revision);
    }
    [TestMethod]
    public async Task RestNoticeAppearsInCatalogCartAndCheckoutWithoutBlockingShopping()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        host.Backend.ShopResting=true;
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var select=await browser.SelectAsync("browse","20");
        foreach(var path in new[]{"/store/20/product/7","/cart","/checkout"})
        {
            using var response=await browser.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
            Assert.IsTrue(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()).Contains("本店休息中，仍可下单，营业后处理。",StringComparison.Ordinal),$"Missing rest notice at {path}");
        }
    }

    [TestMethod]
    public async Task BusinessHoursPostRejectsCrossAccountShopChangesAndMissingAntiforgery()
    {
        await using var host=await WorkspaceTestHost.StartAsync();
        using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var select=await browser.SelectAsync("operations","10");
        using var noCsrf=await Post([]);
        Assert.AreEqual(HttpStatusCode.BadRequest,noCsrf.StatusCode);
        using var tokenResponse=await browser.GetAsync("/__test/token");
        var anti=System.Text.Json.JsonSerializer.Deserialize<string>(await tokenResponse.Content.ReadAsStringAsync())!;
        using var scope=host.App.Services.CreateScope();
        var forms=Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<WebStoreForms>(scope.ServiceProvider);
        var token=forms.Protect(new("alice",20,"其他店"),"business-hours");
        using var stale=await Post(new(){["__RequestVerificationToken"]=anti,["Token"]=token});
        Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        using var bobLogin=await browser.GetAsync("/__test/signin/bob");
        using var bobSelect=await browser.SelectAsync("operations","20");
        using var page=await browser.GetAsync("/operations/business-hours");
        Assert.Contains("本店店主",WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync()));
        Assert.DoesNotContain("<form method=\"post\" action=\"/operations/business-hours/save\"",await page.Content.ReadAsStringAsync());
        Task<HttpResponseMessage> Post(Dictionary<string,string> fields)=>browser.SendAsync(new(HttpMethod.Post,"https://web.test/operations/business-hours/save"){Content=new FormUrlEncodedContent(fields)});
    }

    [TestMethod]
    public void PickerFieldsPreserveMidnightOvernightAndDateClosuresAndRejectIncompleteRows()
    {
        var fields=Enumerable.Range(0,7).ToDictionary(day=>$"Day{day}.Mode",_=>new StringValues("closed"));
        fields["EditorVersion"]="2";fields["TimeZoneId"]="Asia/Shanghai";
        fields["Day1.Mode"]="periods";fields["Day1.Start"]=new(["09:00","22:00"]);fields["Day1.End"]=new(["12:00","00:00"]);
        fields["ExceptionRows"]=new(["0","2"]);
        fields["Exception0.Date"]="2026-12-01";fields["Exception0.Mode"]="closed";
        fields["Exception2.Date"]="2026-12-02";fields["Exception2.Mode"]="periods";
        fields["Exception2.Start"]="22:00";fields["Exception2.End"]="02:00";
        var hours=WebBusinessHours.FromForm(new FormCollection(fields),7);
        Assert.AreEqual(7L,hours.Revision);
        Assert.AreEqual("24:00",hours.Weekly[1].Periods[1].End);
        Assert.AreEqual(0,hours.Exceptions[0].Periods.Length);
        Assert.AreEqual("02:00",hours.Exceptions[1].Periods.Single().End);
        fields["Exception2.Date"]="2026-13-01";
        Assert.ThrowsExactly<ArgumentException>(()=>WebBusinessHours.FromForm(new FormCollection(fields),7));
        fields["Exception2.Date"]="2026-12-02";fields.Remove("Exception2.End");
        Assert.ThrowsExactly<ArgumentException>(()=>WebBusinessHours.FromForm(new FormCollection(fields),7));
        fields["Exception2.End"]="bad";
        Assert.ThrowsExactly<ArgumentException>(()=>WebBusinessHours.FromForm(new FormCollection(fields),7));
        fields["EditorVersion"]="1";
        Assert.ThrowsExactly<ArgumentException>(()=>WebBusinessHours.FromForm(new FormCollection(fields),7));
    }
}
