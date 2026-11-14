using System.Net.Http.Headers;

namespace eShop.PlatformAdmin.API;

public static class IdentityAccountStatus
{
    public static async Task SynchronizeAsync(HttpContext context,Guid person,bool active,CancellationToken ct,
        string? reason=null,bool? expectedActive=null,Guid? operationId=null)
    {
        var authority=context.RequestServices.GetRequiredService<IConfiguration>()["Identity:Url"]?.TrimEnd('/')
            ??throw new ShopRegistrationException("未配置身份服务。",503);
        using var message=new HttpRequestMessage(HttpMethod.Put,$"{authority}/api/identity/admin/accounts/{person:D}/status")
            {Content=JsonContent.Create(new{Active=active,Reason=reason,ExpectedActive=expectedActive,OperationId=operationId})};
        if(!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization,out var bearer))throw new ShopRegistrationException("请刷新管理员身份。",401);
        message.Headers.Authorization=bearer;
        try
        {
            using var response=await context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("ShopOwnerAuthorization").SendAsync(message,ct);
            if(!response.IsSuccessStatusCode)throw new ShopRegistrationException("身份状态同步失败，请刷新后重试。",503);
        }
        catch(HttpRequestException){throw new ShopRegistrationException("身份服务暂不可用，状态操作尚未全部完成，请重试。",503);}
    }
}
