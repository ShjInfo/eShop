using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using eShop.Accounts;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.AspNetCore.TestHost;

namespace Identity.UnitTests;

public sealed partial class UnifiedAuthenticationTests
{
    [TestMethod]
    public async Task DeviceSessionsKeepMultipleLoginsAndRevokeOnlyTheOwnedTarget()
    {
        var (_,name,_,_)=await CreateUser();
        var first=await Login(name);var second=await Login(name);var third=await Login(name);
        var (_,otherName,_,_)=await CreateUser();var other=await Login(otherName);
        using(var describe=await DeviceRequest(first,HttpMethod.Put,"/current-device",new AccountDeviceMetadata("测试电脑","Windows")))
            Assert.AreEqual(HttpStatusCode.NoContent,describe.StatusCode);
        using(var listing=await DeviceRequest(second,HttpMethod.Get,""))
        {
            Assert.AreEqual(HttpStatusCode.OK,listing.StatusCode);
            var rows=(await listing.Content.ReadFromJsonAsync<AccountDeviceSession[]>())!;
            Assert.HasCount(3,rows);Assert.HasCount(1,rows.Where(r=>r.IsCurrent).ToArray());
            Assert.AreEqual(second.SessionId.ToString("D"),rows.Single(r=>r.IsCurrent).SessionId);
            Assert.AreEqual("测试电脑",rows.Single(r=>r.SessionId==first.SessionId.ToString("D")).DeviceName);
            Assert.IsFalse(rows.Any(r=>r.SessionId==other.SessionId.ToString("D")));
            Assert.AreEqual("no-store",listing.Headers.CacheControl?.ToString());
        }
        using(var foreign=await DeviceRequest(second,HttpMethod.Post,"/revoke",new AccountRevokeDeviceRequest(other.SessionId.ToString("D"))))
            Assert.AreEqual(HttpStatusCode.NotFound,foreign.StatusCode);
        using(var current=await DeviceRequest(second,HttpMethod.Post,"/revoke",new AccountRevokeDeviceRequest(second.SessionId.ToString("D").ToUpperInvariant())))
            Assert.AreEqual(HttpStatusCode.Conflict,current.StatusCode);
        using(var revoked=await DeviceRequest(second,HttpMethod.Post,"/revoke",new AccountRevokeDeviceRequest(first.SessionId.ToString("D"))))
            Assert.AreEqual(HttpStatusCode.NoContent,revoked.StatusCode);
        using(var denied=await DeviceRequest(first,HttpMethod.Get,""))Assert.AreEqual(HttpStatusCode.Unauthorized,denied.StatusCode);
        using(var refresh=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(first.RefreshToken,"same-device")))
            Assert.AreEqual(HttpStatusCode.BadRequest,refresh.StatusCode);
        await Context(second.AccessToken);await Context(third.AccessToken);await Context(other.AccessToken);
        var refreshed=await Refresh(_client,third.RefreshToken);await Context(refreshed.AccessToken);
        using(var replay=await DeviceRequest(second,HttpMethod.Post,"/revoke",new AccountRevokeDeviceRequest(first.SessionId.ToString("D"))))
            Assert.AreEqual(HttpStatusCode.NoContent,replay.StatusCode);
        using(var listing=await DeviceRequest(second,HttpMethod.Get,""))
            Assert.HasCount(2,(await listing.Content.ReadFromJsonAsync<AccountDeviceSession[]>())!);
        await using var restarted=await CreateApp();using var fresh=restarted.GetTestClient();
        using var old=new HttpRequestMessage(HttpMethod.Get,"/api/identity/sessions");old.Headers.Authorization=new("Bearer",first.AccessToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await fresh.SendAsync(old)).StatusCode);
    }

    [TestMethod]
    public async Task DeviceSessionsRejectGuestAndInvalidDescriptions()
    {
        using var guestResponse=await _client.PostAsJsonAsync("/api/identity/account/session",new SessionSyncRequest("device-test",Guid.NewGuid().ToString()));
        using var guest=System.Text.Json.JsonDocument.Parse(await guestResponse.Content.ReadAsStringAsync());
        using var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/sessions");
        request.Headers.Authorization=new("Bearer",guest.RootElement.GetProperty("access_token").GetString());
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await _client.SendAsync(request)).StatusCode);
        var (_,name,_,_)=await CreateUser();var token=await Login(name);
        using var invalid=await DeviceRequest(token,HttpMethod.Put,"/current-device",new AccountDeviceMetadata("bad\nname","Windows"));
        Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
    }
    private static Task<HttpResponseMessage> DeviceRequest(AccountTokenResponse token,HttpMethod method,string suffix,object? body=null)
    {
        var request=new HttpRequestMessage(method,"/api/identity/sessions"+suffix);
        request.Headers.Authorization=new("Bearer",token.AccessToken);
        if(body is not null)request.Content=JsonContent.Create(body);
        return _client.SendAsync(request);
    }
}
