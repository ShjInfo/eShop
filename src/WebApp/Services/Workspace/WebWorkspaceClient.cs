using System.Net;
using System.Net.Http.Headers;
using eShop.ConsumptionCalendar;
using eShop.LifeTips;

namespace eShop.WebApp.Services.Workspace;

public sealed class WebWorkspaceException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

public sealed class WebWorkspaceClient(IHttpClientFactory clients)
{
    public Task<WebAccount> AccountAsync(string token, CancellationToken ct) =>
        GetAsync<WebAccount>("WebIdentity", "api/identity/auth/context", token, ct);

    public async Task<LifeTip[]> TodayLifeTipsAsync(CancellationToken ct) =>
        await clients.CreateClient("WebPlatform").GetFromJsonAsync<LifeTip[]>("api/life-tips/today", ct) ?? [];

    public Task<CalendarMonth> ConsumptionCalendarAsync(DateOnly month, string token, CancellationToken ct) =>
        GetAsync<CalendarMonth>("WebIdentity", FormattableString.Invariant($"api/identity/account/consumption-calendar?month={month:yyyy-MM-dd}"), token, ct);

    public Task<eShop.Shop.API.PlatformConsumptionMonth> PlatformConsumptionAsync(DateOnly month, string token, CancellationToken ct) =>
        GetAsync<eShop.Shop.API.PlatformConsumptionMonth>("WebPlatform",
            FormattableString.Invariant($"api/pos-orders/consumption-calendar?month={month:yyyy-MM-dd}"), token, ct);

    public Task<ConsumptionPlan> ReadConsumptionPlanAsync(string token, CancellationToken ct) =>
        GetAsync<ConsumptionPlan>("WebIdentity", "api/identity/account/consumption-calendar/plan", token, ct);

    public async Task SaveConsumptionPlanAsync(ConsumptionPlan plan, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/identity/account/consumption-calendar/plan")
        { Content = JsonContent.Create(plan) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await clients.CreateClient("WebIdentityWrite").SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new WebWorkspaceException(response.StatusCode, "月份已切换，请刷新页面后再保存。");
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new WebWorkspaceException(response.StatusCode, "请填写有效金额，最多保留两位小数。");
        response.EnsureSuccessStatusCode();
    }

    public Task<WebShop[]> ShopsAsync(bool operations, string token, CancellationToken ct) =>
        GetAsync<WebShop[]>("WebPlatform", "api/shops/directory" + (operations ? "?operations=true" : ""), token, ct);

    public Task<WebMaintenanceAccess> MaintenanceAsync(string token, CancellationToken ct) =>
        GetAsync<WebMaintenanceAccess>("WebPlatform", "api/community-captains/access", token, ct);

    public Task<eShop.PlatformBilling.PlatformFeeReport> PlatformFeeReportAsync(string? month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformFeeReport>("WebPlatform", $"api/platform/fee-report?month={Uri.EscapeDataString(month ?? "")}", token, ct);

    public Task<eShop.PlatformBilling.PlatformOpeningStatus> PlatformOpeningAsync(string token,CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformOpeningStatus>("WebPlatform","api/platform/fee-report/accounting/opening",token,ct);

    public Task<eShop.PlatformBilling.PlatformJournalPage> PlatformJournalAsync(string month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformJournalPage>("WebPlatform",
            $"api/platform/fee-report/accounting/journal?month={Uri.EscapeDataString(month)}", token, ct);

    public Task<eShop.PlatformBilling.PlatformJournalTrial> PlatformJournalTrialAsync(string month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformJournalTrial>("WebPlatform",
            $"api/platform/fee-report/accounting/journal/trial?month={Uri.EscapeDataString(month)}", token, ct);

    public Task<eShop.PlatformBilling.PlatformFeeAccountingHeader> PlatformFeeAccountingHeaderAsync(string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformFeeAccountingHeader>("WebPlatform", "api/platform/fee-report/accounting/header", token, ct);

    public Task<eShop.PlatformBilling.PlatformResponsibilityReport> PlatformResponsibilityCentersAsync(string? month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformResponsibilityReport>("WebPlatform",
            $"api/platform/responsibility-centers?month={Uri.EscapeDataString(month ?? "")}", token, ct);

    public Task<eShop.PlatformBilling.PlatformExpenseBook> PlatformHeadquartersExpensesAsync(string month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformExpenseBook>("WebPlatform",
            $"api/platform/responsibility-centers/expenses/headquarters?month={Uri.EscapeDataString(month)}", token, ct);

    public Task<eShop.PlatformBilling.PlatformFeeAccountingReport> PlatformFeeAccountingAsync(string? month, int? shopId,
        int page, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformFeeAccountingReport>("WebPlatform",
            FormattableString.Invariant($"api/platform/fee-report/accounting?month={Uri.EscapeDataString(month ?? "")}&page={page}") +
            (shopId is { } id ? FormattableString.Invariant($"&shopId={id}") : ""), token, ct);

    public Task<eShop.PlatformBilling.PlatformFeeReversal[]> PlatformFeeReversalsAsync(string? month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformFeeReversal[]>("WebPlatform",
            $"api/platform/fee-report/accounting/reversals?month={Uri.EscapeDataString(month ?? "")}", token, ct);

    public Task<eShop.PlatformBilling.PlatformLegacyReceipt[]> PlatformLegacyReceiptsAsync(string? month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformLegacyReceipt[]>("WebPlatform",
            $"api/platform/fee-report/accounting/legacy-receipts?month={Uri.EscapeDataString(month ?? "")}", token, ct);

    public Task<eShop.PlatformBilling.PlatformLedgerMonthStatus> PlatformLedgerMonthAsync(string month, string token, CancellationToken ct) =>
        GetAsync<eShop.PlatformBilling.PlatformLedgerMonthStatus>("WebPlatform",
            $"api/governance/ledger/status?month={Uri.EscapeDataString(month)}", token, ct);

    public Task<WebShop[]> HistoryShopsAsync(string token, CancellationToken ct) =>
        GetAsync<WebShop[]>("WebPlatform", "api/shops/directory?history=true", token, ct);

    public Task<WebShopCapabilities> CapabilitiesAsync(int shopId, string token, CancellationToken ct) =>
        GetAsync<WebShopCapabilities>("WebPlatform", $"api/hosted-shops/{shopId}/api/shop/capabilities", token, ct);

    private async Task<T> GetAsync<T>(string name, string path, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await clients.CreateClient(name).SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new WebWorkspaceException(response.StatusCode, response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "登录会话已失效，请重新登录。",
                HttpStatusCode.Forbidden => "当前账号没有此项权限。",
                _ => "服务暂时不可用，请稍后刷新重试。"
            });
        return await response.Content.ReadFromJsonAsync<T>(ct)
            ?? throw new WebWorkspaceException(HttpStatusCode.BadGateway, "服务未返回有效数据，请稍后刷新。");
    }
}
