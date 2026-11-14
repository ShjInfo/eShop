using System.Net.Http.Headers;

namespace eShop.PlatformAdmin.API;

public static class ShopApplicantDirectory
{
    public static async Task<Dictionary<string, string>> GetNamesAsync(IEnumerable<string> subjects, HttpContext context,
        IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var ids = subjects.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
        if (ids.Length == 0) return names;
        using var client = clients.CreateClient("ShopApplicantDirectory");
        var authority = configuration["Identity:Url"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(authority)) return names;
        foreach (var batch in ids.Chunk(200))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{authority}/api/identity/admin/applicant-names") { Content = JsonContent.Create(batch) };
                if (AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var authorization)) request.Headers.Authorization = authorization;
                using var response = await client.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                var found = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ct);
                if (found is not null)
                    foreach (var pair in found.Where(pair => batch.Contains(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))) names[pair.Key] = pair.Value;
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
            {
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ShopApplicantDirectory")
                    .LogWarning("申请人账号名称查询未完成，保留申请身份编号，不以联系人代替店主。");
            }
        }
        return names;
    }

    public static async Task<IReadOnlyList<ManagedShop>> ResolveShopsAsync(IReadOnlyList<ManagedShop> shops, HttpContext context,
        IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct)
    {
        var names = await GetNamesAsync(shops.Select(shop => shop.ApplicantSubject ?? shop.OwnerSubject).OfType<string>(), context, clients, configuration, ct);
        return shops.Select(shop => (shop.ApplicantSubject ?? shop.OwnerSubject) is not { } owner ? shop : shop with
        { OwnerName = names.TryGetValue(owner, out var name) ? name : $"店主（{owner}，账号名暂不可用）" }).ToList();
    }
}
