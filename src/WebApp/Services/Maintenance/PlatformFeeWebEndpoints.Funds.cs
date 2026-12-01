using System.Globalization;
using System.Text.Json;
using eShop.PlatformBilling;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Maintenance;

internal static partial class PlatformFeeWebEndpoints
{
    private static async Task<IResult> FundsFormAsync(string operation, HttpContext http,
        IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client)
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var month = form["Month"].ToString();
        if (form["Confirmed"] != "true" || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            !long.TryParse(form["BankId"], out var bank) || bank <= 0)
            return Results.BadRequest("请核对月份、银行账户和原始资料。");

        const string api = "api/platform/fee-report/accounting/funds";
        string path;
        object input;
        if (operation == "import")
        {
            path = api + "/import";
            input = new PlatformBankImport(bank, form["Csv"].ToString());
        }
        else if (operation == "match" && long.TryParse(form["StatementId"], out var id) && id > 0)
        {
            path = $"{api}/statements/{id}/match";
            input = new PlatformBankMatch(form["Voucher"].ToString());
        }
        else if (operation == "balance")
        {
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
            return Results.LocalRedirect($"{FinanceRoot}/funds?month={month}&bankId={bank}#bank-statements");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("登记结果暂未确认，请返回资金日记账核对。", statusCode: 503); }
    }
}
