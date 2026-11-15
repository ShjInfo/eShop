using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Shops;

internal sealed record ShopExportTask(Guid TaskId, string Type, string Status, int? RowCount, string? Error,
    DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? DownloadedAt, string? DownloadUrl)
{
    public string Title => Type == "orders" ? "订单 · CSV" : "顾客 · CSV";
    public string Description => Status switch
    {
        "queued" => "排队中", "running" => "生成中", "succeeded" when DownloadedAt.HasValue => "已下载",
        "succeeded" => $"已完成 · {RowCount} 行", "failed" => "失败", "expired" => "已过期", _ => Status
    };
    public string Dates => $"创建 {CreatedAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}" +
        (ExpiresAt is { } expiry ? $" · 有效至 {expiry.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）" : "（北京时间）");
    public bool CanDownload => Status == "succeeded" && DownloadedAt is null && ExpiresAt > DateTimeOffset.UtcNow;
}

public sealed class ShopDataExportService(HttpClient client, ISettingsService settings, IIdentityService identity, QuotaService? quota = null)
{
    private static string Tasks(int shopId) => $"/api/shops/{shopId}/exports";
    private sealed record Created(Guid TaskId);

    internal async Task<Guid> CreateAsync(int shopId, string type, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, Tasks(shopId), JsonContent.Create(new { type, from, to, format = "csv" }), ct, shopId);
        return (await response.Content.ReadFromJsonAsync<Created>(cancellationToken: ct))?.TaskId
            ?? throw new InvalidDataException("未收到导出任务编号。");
    }

    internal async Task<ShopExportTask[]> ListAsync(int shopId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, Tasks(shopId), null, ct, shopId);
        return await response.Content.ReadFromJsonAsync<ShopExportTask[]>(cancellationToken: ct) ?? [];
    }

    internal async Task<string> LinkAsync(int shopId, Guid taskId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, Tasks(shopId) + "/" + taskId, null, ct);
        var task = await response.Content.ReadFromJsonAsync<ShopExportTask>(cancellationToken: ct);
        const string prefix = "/api/exports/download/";
        var path = task?.DownloadUrl;
        if (path is null || !path.StartsWith(prefix, StringComparison.Ordinal) ||
            path.Length != prefix.Length + 64 || !path[prefix.Length..].All(Uri.IsHexDigit))
            throw new InvalidOperationException("下载链接尚不可用、已使用或已过期，请刷新任务。");
        return path;
    }

    internal string AbsoluteLink(string path)
    {
        var gateway = settings.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(gateway)) gateway = LocalBackendEndpoints.Gateway;
        return gateway.TrimEnd('/') + "/platform-admin-api" + path;
    }

    internal Task<HttpResponseMessage> DownloadAsync(string path, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, path, null, ct);

    internal Task<string> QuotaLabelAsync(int shopId) => quota?.LabelAsync("export", shopId) ?? Task.FromResult("");

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct, int? shop = null)
    {
        var token = await identity.GetAuthTokenAsync();
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("请先登录店主账号。");
        using var request = new HttpRequestMessage(method, AbsoluteLink(path)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("X-Machine-Id", settings.MachineId);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (shop.HasValue) quota?.Observe(response, "export", token, shop);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            if (shop.HasValue && (int)response.StatusCode == 402)
                throw new InvalidOperationException(QuotaService.UpgradeMessage);
            var message = response.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized => "请重新登录店主账号。",
                System.Net.HttpStatusCode.Forbidden => "只有本店店主可管理或下载导出任务。",
                System.Net.HttpStatusCode.Gone => "下载链接已使用或过期。",
                _ => "导出服务暂未完成请求，请稍后重试。"
            };
            try
            {
                using var json = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: ct);
                if (shop.HasValue && (int)response.StatusCode == 429 && json?.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
                    code.GetString() == "quota_exceeded")
                    throw new InvalidOperationException(QuotaService.UpgradeMessage);
                if (json?.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                    message = detail.GetString() ?? message;
            }
            catch (JsonException) { }
            throw new InvalidOperationException(message);
        }
    }
}
