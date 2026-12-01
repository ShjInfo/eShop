using System.Net;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class WeatherConfigurationTests
{
    [TestMethod]
    public async Task WeatherPageHasSharedMenuMaskedKeyFileAndSeparateProtectedTestAndSave()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var signin=await browser.GetAsync("/__test/signin/admin");
        using var page=await browser.GetAsync("/maintenance/weather");Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        foreach(var field in new[]{"ApiHost","DeveloperId","ProjectId","CredentialId","PrivateKeyFile","CommunityId"})Assert.Contains("name=\""+field+"\"",html);
        Assert.Contains("data-weather-settings",html);Assert.Contains("私钥已配置",html);Assert.Contains("测试连接",html);Assert.Contains("保存配置",html);Assert.DoesNotContain("PRIVATE KEY",html);Assert.DoesNotContain("PrivateKeyPath",html);
        Assert.IsTrue(Regex.IsMatch(html,"href=\"/maintenance/weather\"[^>]*aria-current=\"page\""));
        var token=Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;Assert.IsTrue(token.Length>0);
        using var invalid=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/maintenance/weather/save"){Content=new FormUrlEncodedContent(Fields(""))});Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);
        var fields=Fields(token);fields["CommunityId"]=CommerceBackend.CommunityId.ToString();
        using var tested=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/maintenance/weather/test"){Content=new FormUrlEncodedContent(fields)});Assert.AreEqual(HttpStatusCode.OK,tested.StatusCode,await tested.Content.ReadAsStringAsync());
        Assert.AreEqual(7,host.Backend.Commerce.WeatherRevision);Assert.AreEqual("/api/platform/weather/test",host.Backend.Commerce.MaintenanceWrites.Single().Path);Assert.DoesNotContain("PRIVATE KEY",await tested.Content.ReadAsStringAsync());
        using var multipart=new MultipartFormDataContent();foreach(var pair in fields)multipart.Add(new StringContent(pair.Value),pair.Key);multipart.Add(new StringContent("SYNTHETIC-PRIVATE-PEM"),"PrivateKeyFile","key.pem");
        using var saved=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/maintenance/weather/save"){Content=multipart});Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode,await saved.Content.ReadAsStringAsync());
        Assert.AreEqual(8,host.Backend.Commerce.WeatherRevision);Assert.AreEqual("SYNTHETIC-PRIVATE-PEM",host.Backend.Commerce.MaintenanceWrites.Last().Body!["privateKeyPem"]!.ToString());Assert.DoesNotContain("SYNTHETIC-PRIVATE-PEM",await saved.Content.ReadAsStringAsync());
        using var oversized=new MultipartFormDataContent();foreach(var pair in Fields(token))oversized.Add(new StringContent(pair.Value),pair.Key);oversized.Add(new StringContent(new string('a',16385)),"PrivateKeyFile","key.pem");
        var count=host.Backend.Commerce.MaintenanceWrites.Count;using var rejected=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/maintenance/weather/save"){Content=oversized});Assert.AreEqual(HttpStatusCode.BadRequest,rejected.StatusCode);Assert.AreEqual(count,host.Backend.Commerce.MaintenanceWrites.Count);
    }
    [TestMethod]
    public async Task OwnerCannotReadOrWriteWeatherEvenWithStaleAdminClaims()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var signin=await browser.GetAsync("/__test/signin/alice");
        using var page=await browser.GetAsync("/maintenance/weather");Assert.DoesNotContain("data-weather-settings",await page.Content.ReadAsStringAsync());
        using var tokenResponse=await browser.GetAsync("/__test/token");var token=System.Text.Json.JsonSerializer.Deserialize<string>(await tokenResponse.Content.ReadAsStringAsync())!;
        foreach(var command in new[]{"save","test"}){using var reply=await browser.SendAsync(new(HttpMethod.Post,"https://web.test/maintenance/weather/"+command){Content=new FormUrlEncodedContent(Fields(token))});Assert.AreEqual(HttpStatusCode.Forbidden,reply.StatusCode);}
        Assert.IsEmpty(host.Backend.Commerce.MaintenanceWrites);
    }
    private static Dictionary<string,string> Fields(string token)=>new(){["__RequestVerificationToken"]=token,["Revision"]="7",["Enabled"]="true",["ApiHost"]="test.qweatherapi.com",["DeveloperId"]="developer",["ProjectId"]="project",["CredentialId"]="credential"};
}
