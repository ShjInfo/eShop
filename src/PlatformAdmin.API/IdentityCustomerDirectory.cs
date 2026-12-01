using System.Net.Http.Headers;

namespace eShop.PlatformAdmin.API;

public static class IdentityCustomerDirectory
{
    internal static async Task<RegistrationCount?> RegistrationCountAsync(DateOnly before,HttpContext context,
        IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
    {
        var path=FormattableString.Invariant($"api/identity/admin/customers/registration-count?before={before:yyyy-MM-dd}");
        var response=await ForwardAsync(HttpMethod.Get,path,null,context,clients,configuration,ct);
        return response is Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult {StatusCode:200,ResponseContent:not null} body
            ? System.Text.Json.JsonSerializer.Deserialize<RegistrationCount>(body.ResponseContent,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
            : null;
    }

    internal sealed record RegistrationCount(int Total,Guid[] People);
    public static Task<IResult> GetRoleEditorAsync(string userId,HttpContext context,IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
        =>ForwardAsync(HttpMethod.Get,$"api/identity/admin/customers/{Uri.EscapeDataString(userId)}/roles",null,context,clients,configuration,ct);

    public static async Task<IResult> SetRolesAsync(string userId,CustomerRolesChange request,HttpContext context,IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
    {
        var current=await GetRoleEditorAsync(userId,context,clients,configuration,ct);
        if(current is not Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult{StatusCode:200,ResponseContent:not null} content)return current;
        try
        {
            using var json=System.Text.Json.JsonDocument.Parse(content.ResponseContent);
            var person=json.RootElement.GetProperty("personGuid");
            var id=person.ValueKind==System.Text.Json.JsonValueKind.String?person.GetGuid():(Guid?)null;
            return await context.RequestServices.GetRequiredService<CommunityCaptainService>().ChangeIdentityRoles(context.User,id,
                request.Roles?.Any(r=>string.Equals(r,"Administrators",StringComparison.OrdinalIgnoreCase)||string.Equals(r,"PlatformAdministrators",StringComparison.OrdinalIgnoreCase))==true,
                ()=>ForwardAsync(HttpMethod.Put,$"api/identity/admin/customers/{Uri.EscapeDataString(userId)}/roles",JsonContent.Create(request),context,clients,configuration,ct),ct);
        }
        catch(ShopRegistrationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode);}
        catch(Exception e)when(e is System.Text.Json.JsonException or Npgsql.NpgsqlException)
        {return Results.Problem(detail:"角色保存结果尚未确认，请重新打开编辑窗口核实；如已更新，可再次保存以同步权限。",statusCode:503);}
    }
    public static async Task<IResult> GetCustomerRolesAsync(HttpContext context,IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
    {
        var result=await ForwardAsync(HttpMethod.Get,"api/identity/admin/customers/roles",null,context,clients,configuration,ct);
        if(result is not Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult {StatusCode:200,ResponseContent:not null} content)return result;
        try
        {
            var role=await context.RequestServices.GetRequiredService<CommunityCaptainService>().Role(context.User,ct);
            var rows=System.Text.Json.Nodes.JsonNode.Parse(content.ResponseContent)?.AsArray()??throw new System.Text.Json.JsonException();
            rows.Add(System.Text.Json.JsonSerializer.SerializeToNode(role,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
            return Results.Content(rows.ToJsonString(),"application/json",statusCode:200);
        }
        catch(ShopRegistrationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode);}
        catch(Exception e)when(e is System.Text.Json.JsonException or Npgsql.NpgsqlException){return Results.Problem(detail:"平台角色暂不可用，请刷新后重试。",statusCode:503);}
    }
    public static async Task<IResult> GetLogsAsync(HttpContext context,IHttpClientFactory clients,IConfiguration configuration,
        CancellationToken ct,int page=1,int pageSize=50)
        =>await ForwardAsync(HttpMethod.Get,$"api/identity/admin/logs?page={page}&pageSize={pageSize}",null,context,clients,configuration,ct);

    public static async Task<IResult> GetActivitiesAsync(HttpContext context,IHttpClientFactory clients,IConfiguration configuration,
        CancellationToken ct,int page=1,int pageSize=50)
        =>await ForwardAsync(HttpMethod.Get,$"api/identity/admin/activity-logs?page={page}&pageSize={pageSize}",null,context,clients,configuration,ct);

    public static async Task<IResult> GetAsync(HttpContext context, IHttpClientFactory clients, IConfiguration configuration,
        CancellationToken ct, int page = 1, int pageSize = 50)
    {
        var result=await ForwardAsync(HttpMethod.Get,$"api/identity/admin/customers?page={page}&pageSize={pageSize}",null,context,clients,configuration,ct);
        if(result is not Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult {StatusCode:200,ResponseContent:not null} content)return result;
        try
        {
            var body=System.Text.Json.Nodes.JsonNode.Parse(content.ResponseContent) as System.Text.Json.Nodes.JsonObject??throw new System.Text.Json.JsonException();
            var items=body["items"] as System.Text.Json.Nodes.JsonArray??throw new System.Text.Json.JsonException();
            var captains=await context.RequestServices.GetRequiredService<CommunityCaptainService>().ActiveCaptains(context.User,ct);
            MergeCaptainRoles(items,captains);
            return Results.Content(body.ToJsonString(),"application/json",statusCode:200);
        }
        catch(ShopRegistrationException e){return Results.Problem(detail:e.Message,statusCode:e.StatusCode);}
        catch(Exception e)when(e is System.Text.Json.JsonException or Npgsql.NpgsqlException){return Results.Problem(detail:"客户角色暂不可用，请刷新后重试。",statusCode:503);}
    }

    internal static void MergeCaptainRoles(System.Text.Json.Nodes.JsonArray items,IReadOnlySet<Guid> captains)
    {
        foreach(var item in items)
        {
            if(item is null)throw new System.Text.Json.JsonException();
            var roles=item["roles"]?.AsArray()??new System.Text.Json.Nodes.JsonArray();
            // Identity owns base roles; community appointments own the additional captain role.
            var names=roles.Select(r=>r?.GetValue<string>()).Where(r=>!string.IsNullOrWhiteSpace(r)&&
                !string.Equals(r,eShop.Community.CommunityCaptainRole.SystemName,StringComparison.OrdinalIgnoreCase))
                .Select(r=>r!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(Guid.TryParse(item["personGuid"]?.GetValue<string>(),out var person)&&captains.Contains(person)&&
                names.Contains("Registered",StringComparer.OrdinalIgnoreCase)&&!names.Contains("Guests",StringComparer.OrdinalIgnoreCase))
                names.Add(eShop.Community.CommunityCaptainRole.SystemName);
            item["roles"]=new System.Text.Json.Nodes.JsonArray(names.Select(n=>System.Text.Json.Nodes.JsonValue.Create(n)).ToArray());
        }
    }

    public static async Task<IResult> SetStatusAsync(string userId,CustomerStatusChange request,HttpContext context,
        IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
        =>await ForwardAsync(HttpMethod.Put,$"api/identity/admin/accounts/by-subject/{Uri.EscapeDataString(userId)}/status",
            JsonContent.Create(request),context,clients,configuration,ct);

    public static Task<IResult> ResetPasswordAsync(string userId,CustomerPasswordResetAuthorization request,HttpContext context,
        IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
        =>ForwardAsync(HttpMethod.Post,$"api/identity/admin/users/{Uri.EscapeDataString(userId)}/reset-password",
            JsonContent.Create(request),context,clients,configuration,ct);

    private static async Task<IResult> ForwardAsync(HttpMethod method,string path,HttpContent? content,HttpContext context,
        IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var authority = configuration["Identity:Url"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(authority))
            return Results.Problem("身份服务尚未配置。", statusCode: 503);
        using var request = new HttpRequestMessage(method, $"{authority}/{path}"){Content=content};
        if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var authorization))
            return Results.Unauthorized();
        request.Headers.Authorization = authorization;
        // A reset returns a one-time secret; never replay an uncertain POST in transport retries.
        using var client = clients.CreateClient(path.EndsWith("/reset-password",StringComparison.Ordinal)?"CustomerPasswordReset":"ShopOwnerAuthorization");
        try
        {
            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            return Results.Content(body, response.Content.Headers.ContentType?.ToString() ?? "application/json", statusCode: (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return Results.Problem("身份服务暂不可用，请稍后刷新客户列表。", statusCode: 503);
        }
    }
}

public sealed record CustomerStatusChange(bool Active,string Reason,bool ExpectedActive,Guid OperationId);
public sealed record CustomerPasswordResetAuthorization(string AdminPassword,string Reason);
public sealed record CustomerRolesChange(string[] Roles,string[] ExpectedRoles,string Reason);
