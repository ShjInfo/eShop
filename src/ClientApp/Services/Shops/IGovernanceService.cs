using System.Net.Http.Headers;
using System.Net.Http.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Shops;

public sealed record GovernanceLedger(string Month, decimal Revenue, decimal Cost, decimal NetIncome,
    decimal? CoverageRate, int CoveredShops, int EligibleShops, decimal ServiceFeeRate, decimal FeeCap,
    DateTimeOffset GeneratedAt, string? SourceReference = null, DateTimeOffset? PublishedAt = null);

public interface IGovernanceService
{
    Task<GovernanceLedger> GetLedgerAsync(string month, CancellationToken ct);
    Task<byte[]> ExportLedgerAsync(string month, string format, CancellationToken ct);
}

internal sealed class GovernanceService(HttpClient client, ISettingsService settings, IIdentityService identity) : IGovernanceService
{
    public async Task<GovernanceLedger> GetLedgerAsync(string month, CancellationToken ct)
    {
        using var response = await GetAsync($"?month={Uri.EscapeDataString(month)}", ct);
        return await response.Content.ReadFromJsonAsync<GovernanceLedger>(cancellationToken: ct)
            ?? throw new InvalidDataException("账本数据为空。");
    }

    public async Task<byte[]> ExportLedgerAsync(string month, string format, CancellationToken ct)
    {
        using var response = await GetAsync($"/export?month={Uri.EscapeDataString(month)}&format={Uri.EscapeDataString(format)}", ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<HttpResponseMessage> GetAsync(string suffix, CancellationToken ct)
    {
        var token = await identity.GetAuthTokenAsync();
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("请先登录。");
        var gateway = settings.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(gateway)) gateway = LocalBackendEndpoints.Gateway;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{gateway.TrimEnd('/')}/platform-admin-api/api/governance/ledger{suffix}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("X-Machine-Id", settings.MachineId);
        var response = await client.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
            throw new HttpRequestException(response.StatusCode switch
            {
                System.Net.HttpStatusCode.NotFound => "该月平台账本尚未发布。",
                System.Net.HttpStatusCode.Forbidden => "只有注册客户可查看平台账本。",
                System.Net.HttpStatusCode.Unauthorized => "登录会话已失效，请重新登录。",
                _ => $"账本请求失败（HTTP {(int)response.StatusCode}）。"
            }, null, response.StatusCode);
    }
}
