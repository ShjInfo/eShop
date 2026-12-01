using System.Net;
using System.Net.Http.Headers;

namespace eShop.PlatformAdmin.API;

public static class PlatformMessageAccess
{
    public sealed record Contacts(bool CanSeePlatformUsers,string[] PlatformUsers,string[] SupportUsers);
    public static async Task<Contacts> GetContactsAsync(HttpContext context)
    {
        var authority=context.RequestServices.GetRequiredService<IConfiguration>()["Identity:Url"]?.TrimEnd('/');
        if(string.IsNullOrWhiteSpace(authority))throw new ShopRegistrationException("联系人服务暂不可用，请稍后刷新。",503);
        try
        {
            using var client=context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("PlatformMessageAccess");
            using var request=new HttpRequestMessage(HttpMethod.Get,$"{authority}/api/identity/account/messaging-access/contacts");
            if(!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization,out var authorization))throw new ShopRegistrationException("请先登录。",401);
            request.Headers.Authorization=authorization;
            using var response=await client.SendAsync(request,context.RequestAborted);
            if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new ShopRegistrationException("当前账号不能查询私信联系人。",(int)response.StatusCode);
            if(!response.IsSuccessStatusCode)throw new ShopRegistrationException("联系人服务暂不可用，请稍后刷新。",503);
            return await response.Content.ReadFromJsonAsync<Contacts>(context.RequestAborted)??throw new ShopRegistrationException("联系人服务未返回有效数据。",503);
        }
        catch(Exception ex)when(ex is HttpRequestException or System.Text.Json.JsonException||ex is TaskCanceledException&&!context.RequestAborted.IsCancellationRequested)
        {throw new ShopRegistrationException("联系人服务暂不可用，请稍后刷新。",503);}
    }
    public sealed record Recipient(string Subject,string UserName);
    public static async Task<Recipient> ResolveRecipientAsync(string userName,HttpContext context,string? subject=null)
    {
        if(subject is null&&(string.IsNullOrWhiteSpace(userName)||userName.Trim().Length>256))
            throw new ShopRegistrationException("请填写收件人的用户名（最多 256 字）。",400);
        var authority=context.RequestServices.GetRequiredService<IConfiguration>()["Identity:Url"]?.TrimEnd('/');
        if(string.IsNullOrWhiteSpace(authority))throw new ShopRegistrationException("暂时无法核验收件人，请稍后重试。",503);
        try
        {
            using var client=context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("PlatformMessageAccess");
            using var request=new HttpRequestMessage(HttpMethod.Post,$"{authority}/api/identity/account/messaging-access/recipient")
            {Content=JsonContent.Create(new{UserName=subject is null?userName.Trim():null,Subject=subject})};
            if(!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization,out var authorization))throw new ShopRegistrationException("请先登录。",401);
            request.Headers.Authorization=authorization;
            using var response=await client.SendAsync(request,context.RequestAborted);
            if(response.StatusCode==HttpStatusCode.NotFound)throw new ShopRegistrationException("收件人不存在或当前无法接收私信，请核对用户名。",400);
            if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new ShopRegistrationException("当前账号无法发送私信，请刷新登录状态。",(int)response.StatusCode);
            if(!response.IsSuccessStatusCode)throw new ShopRegistrationException("暂时无法核验收件人，请稍后重试。",503);
            var recipient=await response.Content.ReadFromJsonAsync<Recipient>(context.RequestAborted);
            return recipient is not null&&!string.IsNullOrWhiteSpace(recipient.Subject)&&(subject is null||recipient.Subject==subject)?recipient:throw new ShopRegistrationException("收件人核验失败，请稍后重试。",503);
        }
        catch(Exception ex)when(ex is HttpRequestException or System.Text.Json.JsonException||ex is TaskCanceledException&&!context.RequestAborted.IsCancellationRequested)
        {throw new ShopRegistrationException("暂时无法核验收件人，请稍后重试。",503);}
    }
    public static async Task<IResult?> CheckAsync(HttpContext context)
    {
        var authority = context.RequestServices.GetRequiredService<IConfiguration>()["Identity:Url"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(authority)) return Unavailable();
        try
        {
            using var client = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("PlatformMessageAccess");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{authority}/api/identity/account/messaging-access");
            if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var authorization)) return Results.Unauthorized();
            request.Headers.Authorization = authorization;
            using var response = await client.SendAsync(request, context.RequestAborted);
            return response.StatusCode switch
            {
                HttpStatusCode.NoContent => null,
                HttpStatusCode.Unauthorized => Results.Unauthorized(),
                HttpStatusCode.Forbidden => Results.Problem("仅未被平台禁用的注册客户可使用私信。", statusCode: 403),
                _ => Unavailable()
            };
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            return Unavailable();
        }
    }

    private static IResult Unavailable() => Results.Problem("暂时无法核验账号状态，请稍后重试。", statusCode: 503);
}
