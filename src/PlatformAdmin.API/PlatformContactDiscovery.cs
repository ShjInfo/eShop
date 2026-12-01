using System.Net.Http.Headers;
using System.Text.Json;
using eShop.Chat;

namespace eShop.PlatformAdmin.API;

public static class PlatformContactDiscovery
{
    public static async Task<T> ForwardAsync<T>(string action,object? input,HttpContext http,CancellationToken ct)
    {
        var origin=http.RequestServices.GetRequiredService<IConfiguration>()["Identity:Url"]?.TrimEnd('/');
        if(string.IsNullOrWhiteSpace(origin))throw new ShopRegistrationException("身份服务暂不可用。",503);
        using var request=new HttpRequestMessage(input is null?HttpMethod.Get:HttpMethod.Post,origin+"/api/identity/contact-discovery/"+action);
        if(!AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization,out var authorization))throw new ShopRegistrationException("请先登录。",401);
        request.Headers.Authorization=authorization;if(input is not null)request.Content=JsonContent.Create(input);
        using var client=http.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("ContactDiscovery");
        try{
            using var response=await client.SendAsync(request,ct);
            if(!response.IsSuccessStatusCode){
                var detail="联系人发现暂不可用，请稍后重试。";
                try{var error=await response.Content.ReadFromJsonAsync<JsonElement>(ct);if(error.TryGetProperty("detail",out var d))detail=d.GetString()??detail;}catch(JsonException){}
                throw new ShopRegistrationException(detail,(int)response.StatusCode);
            }
            return await response.Content.ReadFromJsonAsync<T>(ct)??throw new ShopRegistrationException("联系人发现未返回有效结果。",503);
        }catch(Exception ex)when(ex is HttpRequestException||ex is TaskCanceledException&&!ct.IsCancellationRequested){throw new ShopRegistrationException("联系人发现暂不可用，请稍后重试。",503);}
    }
}

public sealed partial class PlatformAdminRepository
{
    public async Task<ContactEntry> RequestDiscoveredContactAsync(ContactDiscoveryRecipient target,string actor,Guid person,string name,CancellationToken ct)
    {
        if(target.Subject==actor||target.Person==person)throw new ShopRegistrationException("不能添加自己。",400);
        await using var db=new Npgsql.NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await RequireContactPersonAsync(db,tx,person,ct);await RequireContactPersonAsync(db,tx,target.Person,ct);
        return await RecordContactRequestAsync(db,tx,actor,person,name,target.Subject,target.Person,target.Name,ct);
    }
}
