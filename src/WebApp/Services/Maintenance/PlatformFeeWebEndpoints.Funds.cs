using System.Globalization;
using System.Text.Json;
using eShop.PlatformBilling;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Maintenance;

internal static partial class PlatformFeeWebEndpoints
{
    private static async Task<IResult> InvestorPackageExportAsync(string? month, string? scope, string? version, string? format, bool? released,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
        if (format is not ("pdf" or "xlsx") || version is not { Length: 64 } || !version.All(Uri.IsHexDigit) ||
            !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return Results.BadRequest("请选择有效的资料包版本及格式。");
        var target = $"api/platform/fee-report/accounting/investor-package/export?month={month}&scope={Uri.EscapeDataString(scope ?? "month")}&version={version}&format={format}&released={(released == true ? "true" : "false")}";
        try
        {
            var (content, type) = await client.MaintenanceFileAsync(target);
            return Results.File(content, type, $"investor-{(released == true ? "approved" : "preview")}-{month}-{version[..12]}.{format}");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("投资人资料包暂不可下载，请刷新。", statusCode: 503); }
    }

    private static async Task<IResult> InvestorPackageApproveAsync(HttpContext http, IAntiforgery antiforgery,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var month = form["Month"].ToString();
        var version = form["Version"].ToString();
        var scope = Uri.EscapeDataString(form["Scope"].FirstOrDefault() ?? "month");
        if (form["Confirmed"] != "true" || version.Length != 64 || !version.All(Uri.IsHexDigit) ||
            !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return Results.BadRequest("请确认金额、披露材料和审计状态。");
        try
        {
            await client.MaintenanceAsync($"api/platform/fee-report/accounting/investor-package/releases?month={month}&scope={scope}",
                HttpMethod.Post, JsonSerializer.SerializeToNode(new PlatformInvestorApproval(version, true)));
            return Results.LocalRedirect($"{FinanceRoot}/investor-package?month={month}&scope={scope}#approved-packages");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("批准结果暂不可确认，请查看已批准版本。", statusCode: 503); }
    }

    private static async Task<IResult> InvestorPackageDisclosureAsync(HttpContext http, IAntiforgery antiforgery,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var month = Uri.EscapeDataString(form["Month"].ToString());
        var scope = Uri.EscapeDataString(form["Scope"].FirstOrDefault() ?? "month");
        var matter = form["Matter"].ToString();
        const NumberStyles style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;
        var profitOk = decimal.TryParse(form["ProfitImpact"], style, CultureInfo.InvariantCulture, out var profit);
        var cashOk = decimal.TryParse(form["CashImpact"], style, CultureInfo.InvariantCulture, out var cash);
        if (matter != "none" && (!profitOk || !cashOk))
            return Results.BadRequest("请填写利润和现金流影响，金额为零时请填 0。");
        var disclosure = new PlatformInvestorDisclosure(form["Audit"].ToString(), matter,
            matter == "none" ? "none" : form["Frequency"].ToString(), matter == "none" ? null : profit,
            matter == "none" ? null : cash);
        try
        {
            await client.MaintenanceAsync($"api/platform/fee-report/accounting/investor-package/disclosure?month={month}&scope={scope}",
                HttpMethod.Post, JsonSerializer.SerializeToNode(disclosure));
            return Results.LocalRedirect($"{FinanceRoot}/investor-package?month={month}&scope={scope}");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("披露配置保存结果暂不可确认，请刷新。", statusCode: 503); }
    }

    private static async Task<IResult> SettlementCycleExportAsync(HttpContext http, WebWorkspaceContext workspace, WebStoreClient client)
    {
        if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
        var query = http.Request.Query;
        var format = query["format"].ToString();
        var table = query["table"].ToString();
        if (format is not ("pdf" or "xlsx" or "csv") || table is not ("balances" or "lines" or "goods" or "goods-payments"))
            return Results.BadRequest("请选择结算报告及输出格式。");
        var target = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("api/platform/fee-report/accounting/settlement-cycle/export",
            new[] { "start", "end", "kind", "shopId", "campaign", "version", "table", "format" }
                .Where(query.ContainsKey).Select(key => new KeyValuePair<string, string?>(key, query[key].ToString())));
        try
        {
            var (content, type) = await client.MaintenanceFileAsync(target);
            return Results.File(content, type, $"platform-settlement-{table}.{format}");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("结算报告暂不可下载，请刷新。", statusCode: 503); }
    }

    private static async Task<IResult> StatementsExportAsync(HttpContext http, WebWorkspaceContext workspace, WebStoreClient client)
    {
        if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
        var form = http.Request.Query;
        var month = form["month"].ToString();
        var table = form["table"].ToString();
        var format = form["format"].ToString();
        if (table is not ("balance" or "profit" or "cash" or "equity" or "ledger" or "ledger-balance") || format is not ("csv" or "pdf" or "xlsx") ||
            !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return Results.BadRequest("请选择会计报表和输出格式。");
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("api/platform/fee-report/accounting/statements/export",
            new Dictionary<string, string?> { ["month"] = month, ["table"] = table, ["format"] = format,
                ["range"] = form["range"].ToString(), ["revision"] = form["revision"].ToString() });
        try
        {
            var (content, type) = await client.MaintenanceFileAsync(query);
            return Results.File(content, type, $"platform-{table}-{month}.{format}");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("报表暂不可下载，请稍后刷新。", statusCode: 503); }
    }

    private static async Task<IResult> LedgerPeriodFormAsync(HttpContext http, IAntiforgery antiforgery,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var month = form["Month"].ToString();
        if (form["Confirmed"] != "true" || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _) || !int.TryParse(form["Version"], out var version))
            return Results.BadRequest("请核对会计期间和办理依据。");
        var input = new PlatformLedgerPeriodInput(month, form["Action"].ToString(), version, form["Reason"].ToString());
        try
        {
            await client.MaintenanceAsync("api/platform/fee-report/accounting/ledger/period", HttpMethod.Post, JsonSerializer.SerializeToNode(input));
            return Results.LocalRedirect($"{FinanceRoot}/ledger/period?month={month}");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("办理结果暂未确认，请返回总账期间核对。", statusCode: 503); }
    }

    private static async Task<IResult> LedgerArchiveAsync(int version, string? month, WebWorkspaceContext workspace, WebStoreClient client)
    {
        if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
        if (version <= 0 || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return Results.BadRequest("请选择归档月份和版本。");
        try
        {
            var (content, type) = await client.MaintenanceFileAsync($"api/platform/fee-report/accounting/ledger/period/archive/{version}?month={month}");
            return Results.File(content, type, $"platform-ledger-{month}-v{version}.json");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("归档暂不可下载，请稍后刷新。", statusCode: 503); }
    }

    private static async Task<IResult> PeriodAdjustmentFormAsync(HttpContext http, IAntiforgery antiforgery,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (form["Confirmed"] != "true" || !Guid.TryParse(form["Id"], out var id) ||
            !DateOnly.TryParseExact(form["PostingDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
            !decimal.TryParse(form["Amount"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            return Results.BadRequest("请核对日期、金额和原始依据后确认。");
        var input = new PlatformPeriodAdjustmentInput(id, form["Kind"].ToString(), form["Center"].ToString(),
            day, form["Auxiliary"].ToString(), form["Reference"].ToString(), form["Note"].ToString(), amount);
        try
        {
            await client.MaintenanceAsync("api/platform/fee-report/accounting/ledger/adjustments", HttpMethod.Post,
                JsonSerializer.SerializeToNode(input));
            return Results.LocalRedirect($"{FinanceRoot}/ledger?month={day:yyyy-MM}&view=sequence&voucher=PGV-{id:D}#original-voucher");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("过账结果暂未确认，请按原单编号核对。", statusCode: 503); }
    }

    private static async Task<IResult> FundsOperationFormAsync(HttpContext http, IAntiforgery antiforgery,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (form["Confirmed"] != "true" || !Guid.TryParse(form["Id"], out var id) ||
            !DateOnly.TryParseExact(form["PostingDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
            !decimal.TryParse(form["Amount"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            return Results.BadRequest("请核对原单、日期和金额后确认。");
        var input = new PlatformFundsOperationInput(id, form["Kind"].ToString(), day, form["Reference"].ToString(),
            form["Party"].ToString(), amount, long.TryParse(form["BankId"], out var bank) ? bank : null,
            Guid.TryParse(form["Origin"], out var origin) ? origin : null, Guid.TryParse(form["Target"], out var target) ? target : null);
        try
        {
            await client.MaintenanceAsync("api/platform/fee-report/accounting/funds/operations", HttpMethod.Post,
                JsonSerializer.SerializeToNode(input));
            return Results.LocalRedirect($"{FinanceRoot}/fund-operations#fund-activity");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("登记结果暂未确认，请刷新后核对原单号。", statusCode: 503); }
    }

    private static async Task<IResult> FundsFormAsync(string operation, HttpContext http,
        IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client)
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var month = form["Month"].ToString();
        if (form["Confirmed"] != "true" || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return Results.BadRequest("请核对月份及原始资料。");

        const string api = "api/platform/fee-report/accounting/funds";
        string path;
        object input;
        long? selectedBank = null;
        if (operation == "opening")
        {
            if (!long.TryParse(form["Revision"], out var revision) || revision <= 0)
                return Results.BadRequest("请刷新开账记录。");
            var amounts = new Dictionary<long, decimal>();
            foreach (var field in form.Where(field => field.Key.StartsWith("Opening-", StringComparison.Ordinal)))
            {
                if (!long.TryParse(field.Key.AsSpan(8), out var bankId) ||
                    !decimal.TryParse(field.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ||
                    !amounts.TryAdd(bankId, amount))
                    return Results.BadRequest("请填写各银行账户的期初金额。");
            }
            path = api + "/opening";
            input = new PlatformBankOpeningInput(revision, amounts);
        }
        else if (!long.TryParse(form["BankId"], out var bank) || bank <= 0)
            return Results.BadRequest("请选择银行账户。");
        else if (operation == "import")
        {
            selectedBank = bank;
            path = api + "/import";
            input = new PlatformBankImport(bank, form["Csv"].ToString());
        }
        else if (operation == "match" && long.TryParse(form["StatementId"], out var id) && id > 0)
        {
            selectedBank = bank;
            path = $"{api}/statements/{id}/match";
            input = new PlatformBankMatch(form["Voucher"].ToString());
        }
        else if (operation == "balance")
        {
            selectedBank = bank;
            const NumberStyles style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;
            if (!decimal.TryParse(form["Opening"], style, CultureInfo.InvariantCulture, out var opening) ||
                !decimal.TryParse(form["Closing"], style, CultureInfo.InvariantCulture, out var closing))
                return Results.BadRequest("请填写银行期初与期末余额。");
            path = $"{api}/{month}/{bank}/balance";
            input = new PlatformBankClosingInput(opening, closing);
        }
        else return Results.BadRequest("无效的资金日记账操作。");

        try
        {
            await client.MaintenanceAsync(path, HttpMethod.Post, JsonSerializer.SerializeToNode(input));
            return Results.LocalRedirect(selectedBank is { } selected
                ? $"{FinanceRoot}/funds?month={month}&bankId={selected}#bank-statements"
                : $"{FinanceRoot}/funds?month={month}#bank-books");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("登记结果暂未确认，请返回资金日记账核对。", statusCode: 503); }
    }
}
