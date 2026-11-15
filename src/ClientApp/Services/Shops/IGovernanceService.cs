using System.Net.Http.Headers;
using System.Net.Http.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Shops;

public sealed record GovernanceLedger(string Month, decimal Revenue, decimal Cost, decimal NetIncome,
    decimal? CoverageRate, int CoveredShops, int EligibleShops, decimal ServiceFeeRate, decimal FeeCap,
    DateTimeOffset GeneratedAt, string? SourceReference = null, DateTimeOffset? PublishedAt = null);

public sealed record CommitteeProposal(long Id, string Title, string Category, string State, string? Outcome, string? Body, string? LedgerSource, DateOnly? LedgerMonth);
public sealed record CommitteeTotals(int Eligible, int Participating, int Yes, int No, int Abstain);
public sealed record CommitteeAudit(string Action, DateTimeOffset CreatedAt, string? BeforeState, string? AfterState);
public sealed record CommitteeDetail(CommitteeProposal Proposal, CommitteeTotals? Totals, CommitteeAudit[] Timeline, bool CanVote, bool CanManage);

public interface IGovernanceService
{
    Task<GovernanceLedger> GetLedgerAsync(string month, CancellationToken ct);
    Task<byte[]> ExportLedgerAsync(string month, string format, CancellationToken ct);
    Task<CommitteeProposal[]> ListProposalsAsync(CancellationToken ct);
    Task<CommitteeDetail> GetProposalAsync(long id, CancellationToken ct);
    Task VoteAsync(long id, string choice, CancellationToken ct);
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

    private Task<HttpResponseMessage> GetAsync(string suffix, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "/ledger" + suffix, null, ct);

    public async Task<CommitteeProposal[]> ListProposalsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/committee/proposals", null, ct);
        return await response.Content.ReadFromJsonAsync<CommitteeProposal[]>(cancellationToken: ct) ?? [];
    }

    public async Task<CommitteeDetail> GetProposalAsync(long id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/committee/proposals/{id}", null, ct);
        return await response.Content.ReadFromJsonAsync<CommitteeDetail>(cancellationToken: ct)
            ?? throw new InvalidDataException("提案数据为空。");
    }

    public async Task VoteAsync(long id, string choice, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, $"/committee/proposals/{id}/vote", JsonContent.Create(new { choice }), ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string suffix, HttpContent? content, CancellationToken ct)
    {
        var token = await identity.GetAuthTokenAsync();
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("请先登录。");
        var gateway = settings.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(gateway)) gateway = LocalBackendEndpoints.Gateway;
        using var request = new HttpRequestMessage(method, $"{gateway.TrimEnd('/')}/platform-admin-api/api/governance{suffix}") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("X-Machine-Id", settings.MachineId);
        var response = await client.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
            throw new HttpRequestException(response.StatusCode switch
            {
                System.Net.HttpStatusCode.NotFound => suffix.StartsWith("/ledger", StringComparison.Ordinal) ? "该月平台账本尚未发布。" : "未找到提案。",
                System.Net.HttpStatusCode.Conflict => "当前状态不允许该操作，或已提交过。",
                System.Net.HttpStatusCode.Forbidden => "只有注册客户可查看平台账本。",
                System.Net.HttpStatusCode.Unauthorized => "登录会话已失效，请重新登录。",
                _ => $"账本请求失败（HTTP {(int)response.StatusCode}）。"
            }, null, response.StatusCode);
    }
}
