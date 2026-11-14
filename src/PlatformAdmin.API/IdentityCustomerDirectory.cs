using System.Net.Http.Headers;

namespace eShop.PlatformAdmin.API;

public static class IdentityCustomerDirectory
{
    public static async Task<IResult> GetCustomerRolesAsync(HttpContext context,IHttpClientFactory clients,IConfiguration configuration,CancellationToken ct)
        =>await ForwardAsync(HttpMethod.Get,"api/identity/admin/customers/roles",null,context,clients,configuration,ct);
    public static async Task<IResult> GetLogsAsync(HttpContext context,IHttpClientFactory clients,IConfiguration configuration,
        CancellationToken ct,int page=1,int pageSize=50)
        =>await ForwardAsync(HttpMethod.Get,$"api/identity/admin/logs?page={page}&pageSize={pageSize}",null,context,clients,configuration,ct);

    public static async Task<IResult> GetActivitiesAsync(HttpContext context,IHttpClientFactory clients,IConfiguration configuration,
        CancellationToken ct,int page=1,int pageSize=50)
        =>await ForwardAsync(HttpMethod.Get,$"api/identity/admin/activity-logs?page={page}&pageSize={pageSize}",null,context,clients,configuration,ct);

    public static async Task<IResult> GetAsync(HttpContext context, IHttpClientFactory clients, IConfiguration configuration,
        CancellationToken ct, int page = 1, int pageSize = 50)
        =>await ForwardAsync(HttpMethod.Get,$"api/identity/admin/customers?page={page}&pageSize={pageSize}",null,context,clients,configuration,ct);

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
