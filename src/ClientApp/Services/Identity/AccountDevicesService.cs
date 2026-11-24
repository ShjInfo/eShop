using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using eShop.Accounts;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Identity;

public sealed class AccountDevicesService(HttpClient client,ISettingsService settings,IIdentityService identity)
{
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method,string suffix,HttpContent content,CancellationToken ct)
    {
        var token=await identity.GetAuthTokenAsync();
        if(string.IsNullOrEmpty(token))throw new InvalidOperationException("请先登录后管理登录设备。");
        using var request=new HttpRequestMessage(method,settings.IdentityEndpointBase.TrimEnd('/')+"/api/identity/sessions"+suffix){Content=content};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        var response=await client.SendAsync(request,ct);
        if(response.IsSuccessStatusCode)return response;
        var code=response.StatusCode;response.Dispose();
        if(code==HttpStatusCode.Unauthorized)
        {
            // Revalidate through the normal identity flow so revoked credentials also
            // clear the customer context and its cached cart/message counts.
            ct.ThrowIfCancellationRequested();
            await identity.RefreshSessionAsync();
            throw new InvalidOperationException("当前登录已失效，请重新登录。");
        }
        throw new InvalidOperationException(code switch{
            HttpStatusCode.NotFound=>"该登录会话已不存在，请刷新列表。",
            HttpStatusCode.Conflict=>"不能在此退出当前设备，请使用退出登录。",
            _=>"暂时无法管理登录设备，请稍后重试。"});
    }
    public async Task<AccountDeviceSession[]> ListAsync(CancellationToken ct)
    {
        using var response=await SendAsync(HttpMethod.Get,"",null,ct);
        return await response.Content.ReadFromJsonAsync(EShopJsonSerializerContext.Default.AccountDeviceSessionArray,ct)??[];
    }
    public async Task DescribeCurrentAsync(CancellationToken ct)
    {
        var platform=DeviceInfo.Current.Platform.ToString();
        var model=DeviceInfo.Current.Model;
        var name=string.IsNullOrWhiteSpace(model)?platform:platform+" · "+model;
        var metadata=new AccountDeviceMetadata(name.Length>80?name[..80]:name,platform);
        using var response=await SendAsync(HttpMethod.Put,"/current-device",JsonContent.Create(metadata,EShopJsonSerializerContext.Default.AccountDeviceMetadata),ct);
    }
    public async Task RevokeAsync(string sessionId,CancellationToken ct)
    {
        using var response=await SendAsync(HttpMethod.Post,"/revoke",JsonContent.Create(new AccountRevokeDeviceRequest(sessionId),EShopJsonSerializerContext.Default.AccountRevokeDeviceRequest),ct);
    }
}
