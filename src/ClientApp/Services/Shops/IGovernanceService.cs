using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Net.Http.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Shops;

public sealed record GovernanceLedger(string Month, decimal Revenue, decimal Cost, decimal NetIncome,
    decimal? CoverageRate, int CoveredShops, int EligibleShops, decimal ServiceFeeRate, decimal FeeCap,
    DateTimeOffset GeneratedAt, string? SourceReference = null, DateTimeOffset? PublishedAt = null);

public sealed record GroupBuyingLedger(decimal Procurement, decimal Savings,
    [property: System.Text.Json.Serialization.JsonPropertyName("platform_fee")] decimal PlatformFee);

public sealed record CommitteeProposal(long Id, string Title, string Category, string State, string? Outcome, string? Body, string? LedgerSource, DateOnly? LedgerMonth);
public sealed record CommitteeTotals(int Eligible, int Participating, int Yes, int No, int Abstain);
public sealed record CommitteeAudit(string Action, DateTimeOffset CreatedAt, string? BeforeState, string? AfterState);
public sealed record CommitteeDetail(CommitteeProposal Proposal, CommitteeTotals? Totals, CommitteeAudit[] Timeline,
    bool CanVote, bool CanManage, bool IsMember, bool CanSecond, bool HasVoted)
{
    internal bool IsElector { get; init; }
    internal bool HasActiveSecond { get; init; }
}

public sealed record CommitteeList(CommitteeProposal[] Proposals, bool IsMember);
public sealed record CommitteeDraft(string Title, string Body, string Category, string? LedgerMonth);
public enum CommitteeAction { Open, Second, StartVoting, Close, Publish }

public interface IGovernanceService
{
    Task<GroupBuyingLedger> GetGroupBuyingLedgerAsync(long clusterId, string month, CancellationToken ct);
    Task<GovernanceLedger> GetLedgerAsync(string month, CancellationToken ct);
    Task<byte[]> ExportLedgerAsync(string month, string format, CancellationToken ct);
    Task<CommitteeList> ListProposalsAsync(CancellationToken ct);
    Task<long> CreateProposalAsync(CommitteeDraft draft, CancellationToken ct);
    Task ApplyProposalActionAsync(long id, CommitteeAction action, CancellationToken ct);
    Task<CommitteeDetail> GetProposalAsync(long id, CancellationToken ct);
    Task VoteAsync(long id, string choice, CancellationToken ct);
}

internal sealed class GovernanceService(HttpClient client, ISettingsService settings, IIdentityService identity) : IGovernanceService
{
    public async Task<GroupBuyingLedger> GetGroupBuyingLedgerAsync(long clusterId, string month, CancellationToken ct)
    {
        var gateway = settings.GatewayCatalogEndpointBase;
        if (string.IsNullOrWhiteSpace(gateway)) gateway = LocalBackendEndpoints.Gateway;
        using var response = await client.GetAsync(FormattableString.Invariant(
            $"{gateway.TrimEnd('/')}/platform-admin-api/api/group-buying/public/ledger?clusterId={clusterId}&month={Uri.EscapeDataString(month)}"), ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<GroupBuyingLedger>(cancellationToken: ct)
            ?? throw new InvalidDataException("集采账本数据为空。");
    }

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

    public async Task<CommitteeList> ListProposalsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/committee/proposals", null, ct);
        var proposals = await response.Content.ReadFromJsonAsync<CommitteeProposal[]>(cancellationToken: ct) ?? [];
        return new CommitteeList(proposals, HasHeader(response, "X-Committee-Member"));
    }

    public async Task<CommitteeDetail> GetProposalAsync(long id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/committee/proposals/{id}", null, ct);
        var detail = await response.Content.ReadFromJsonAsync<CommitteeDetail>(cancellationToken: ct)
            ?? throw new InvalidDataException("提案数据为空。");
        return detail with
        {
            IsElector = HasHeader(response, "X-Committee-Elector"),
            HasActiveSecond = HasHeader(response, "X-Committee-Active-Second")
        };
    }

    private static bool HasHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) &&
        values.Any(value => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));

    private sealed record CreatedProposal(long Id);

    public async Task<long> CreateProposalAsync(CommitteeDraft draft, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "/committee/proposals", JsonContent.Create(draft), ct);
        var created = await response.Content.ReadFromJsonAsync<CreatedProposal>(cancellationToken: ct)
            ?? throw new InvalidDataException("未收到新提案编号。");
        return created.Id;
    }

    public async Task ApplyProposalActionAsync(long id, CommitteeAction action, CancellationToken ct)
    {
        var segment = action switch
        {
            CommitteeAction.Open => "open",
            CommitteeAction.Second => "second",
            CommitteeAction.StartVoting => "start-voting",
            CommitteeAction.Close => "close",
            CommitteeAction.Publish => "publish",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        using var response = await SendAsync(HttpMethod.Post, $"/committee/proposals/{id}/{segment}", null, ct);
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
        {
            if (suffix.StartsWith("/committee/", StringComparison.Ordinal))
                throw new HttpRequestException(await CommitteeErrorAsync(response, ct), null, response.StatusCode);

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

    private static async Task<string> CommitteeErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            try
            {
                using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: ct);
                if (body?.RootElement.ValueKind == JsonValueKind.Object &&
                    body.RootElement.TryGetProperty("detail", out var detail) &&
                    detail.ValueKind == JsonValueKind.String &&
                    detail.GetString() is { Length: > 0 } text)
                    return text;
            }
            catch (JsonException) { }
            catch (NotSupportedException) { }
        }

        return response.StatusCode switch
        {
            HttpStatusCode.BadRequest => "提案资料无效，请检查标题、正文和账本月份。",
            HttpStatusCode.Forbidden => "当前账号无权执行此委员会操作。",
            HttpStatusCode.Conflict => "当前提案状态不允许此操作，或操作已提交。请刷新后确认。",
            HttpStatusCode.NotFound => "该提案不存在或当前账号无权查看。",
            HttpStatusCode.Unauthorized => "登录会话已失效，请重新登录。",
            _ => "委员会服务暂时无法完成请求，请稍后重试。"
        };
    }
}
