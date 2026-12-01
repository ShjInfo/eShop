using System.Globalization;
using System.Text.Json;
using eShop.PlatformBilling;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Maintenance;

internal static class PlatformFeeWebEndpoints
{
    internal static void MapPlatformFeeWeb(this WebApplication app)
    {
        app.MapPost("/maintenance/platform-finance/expenses",
            (HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
                RecordExpenseAsync(null, http, antiforgery, workspace, client)).RequireAuthorization();

        app.MapPost("/maintenance/responsibility-centers/{districtId:guid}/expenses",
            (Guid districtId, HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
                RecordExpenseAsync(districtId, http, antiforgery, workspace, client)).RequireAuthorization();

        app.MapPost("/maintenance/responsibility-centers/{districtId:guid}/bank-accounts", async (Guid districtId,
            HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!(await workspace.GetAsync()).IsCommunityCaptain) return Results.StatusCode(403);
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form["Confirmed"] != "true") return Results.BadRequest("请核对账户确属本区后确认。");
            var month = form["Month"].ToString();
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                return Results.BadRequest("统计月份无效。");
            try
            {
                await client.MaintenanceAsync($"api/platform/responsibility-centers/{districtId:D}/bank-accounts", HttpMethod.Post,
                    JsonSerializer.SerializeToNode(new PlatformDistrictBankInput(form["Label"].ToString())));
                return Results.LocalRedirect($"/maintenance/responsibility-centers?month={month}#expenses");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("付款账户登记结果暂未确认，请返回小区财务核对。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/fee-report/{month}/{district:guid}/{shop:int}", async (string month, Guid district,
            int shop, HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var period))
                return Results.BadRequest("统计月份无效。");
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var action = form["Action"].ToString();
            var tool = bool.TryParse(form["ToolBillable"], out var eligible) ? eligible : (bool?)null;
            var amount = decimal.TryParse(form["Amount"], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var parsed) ? parsed : (decimal?)null;
            if (form["Confirmed"] != "true") return Results.BadRequest("请先核对凭据及金额。");
            var receiptDate = DateOnly.TryParseExact(form["ReceiptDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var actualDate) ? actualDate : (DateOnly?)null;
            var bankAccountId = long.TryParse(form["BankAccountId"], NumberStyles.None, CultureInfo.InvariantCulture,
                out var accountId) ? accountId : (long?)null;
            var input = new PlatformFeeCommand(action, form["Reference"].ToString(), tool, amount, receiptDate, bankAccountId);
            var key = period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            try
            {
                await client.MaintenanceAsync($"api/platform/fee-report/{key}/{shop}", HttpMethod.Post, JsonSerializer.SerializeToNode(input));
                return Results.LocalRedirect($"/maintenance?feeMonth={key}&feeDistrict={district}&feeShop={shop}#fee-record");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("登记结果暂未确认，请返回月报核对原凭据。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/opening",async(HttpContext http,IAntiforgery antiforgery,
            WebWorkspaceContext workspace,WebStoreClient client)=>{
            try{await antiforgery.ValidateRequestAsync(http);}
            catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新。");}
            if(!(await workspace.GetAsync()).IsPlatformAdmin)return Results.Forbid();
            var form=await http.Request.ReadFormAsync(http.RequestAborted);
            var names=new[]{"Cash","Bank","Receivable","MerchantPayable","OtherAssets","OtherLiabilities","Equity"};
            var amounts=new decimal[7];
            if(!long.TryParse(form["Revision"],out var revision)||!DateOnly.TryParseExact(form["OpeningDate"],"yyyy-MM-dd",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))return Results.BadRequest("开账日期或版本无效。");
            for(var i=0;i<names.Length;i++)
                if(!decimal.TryParse(form[names[i]],NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out amounts[i]))return Results.BadRequest("请填写完整的期初金额，确认为零时填0。");
            var confirm=form["Action"]=="confirm";
            if(confirm&&form["Confirmed"]!="true")return Results.BadRequest("请核对余额来源及开账日期后勾选确认。");
            try{
                await client.MaintenanceAsync("api/platform/fee-report/accounting/opening",HttpMethod.Post,
                    JsonSerializer.SerializeToNode(new PlatformOpeningInput(revision,date,amounts[0],amounts[1],amounts[2],
                        amounts[3],amounts[4],amounts[5],amounts[6],confirm)));
                return Results.LocalRedirect("/maintenance/platform-finance#platform-opening");
            }catch(WebWorkspaceException error){return Results.Problem(error.Message,statusCode:(int)error.Status);}
            catch(Exception error)when(error is HttpRequestException or TaskCanceledException){
                return Results.Problem("保存结果暂未确认，请返回财务期初记录核对后重试。",statusCode:503);
            }
        }).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/setup", async (HttpContext http, IAntiforgery antiforgery,
            WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form["Confirmed"] != "true") return Results.BadRequest("请核对签约主体和账户后确认。");
            var input = new PlatformFeeAccountingSetup(form["LegalName"].ToString(), form["BankLabel"].ToString());
            try
            {
                await client.MaintenanceAsync("api/platform/fee-report/accounting/setup", HttpMethod.Post, JsonSerializer.SerializeToNode(input));
                return Results.LocalRedirect("/maintenance/platform-finance#fee-account-setup");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("登记结果暂未确认，请返回平台财务核对。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/group-buying/{campaignId:long}/{shopId:int}/receipt", async (
            long campaignId, int shopId, HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form["Confirmed"] != "true" || !DateOnly.TryParseExact(form["ReceiptDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || !long.TryParse(form["BankAccountId"], NumberStyles.None,
                CultureInfo.InvariantCulture, out var bankId) || !decimal.TryParse(form["Amount"], NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var amount))
                return Results.BadRequest("请核对银行账户、到账日期、流水编号及金额。");
            var input = new PlatformFeeReceipt(form["Reference"].ToString(), amount, date, bankId);
            var month = Uri.EscapeDataString(form["Month"].ToString());
            try
            {
                await client.MaintenanceAsync($"api/platform/fee-report/accounting/group-buying/{campaignId}/{shopId}/receipt",
                    HttpMethod.Post, JsonSerializer.SerializeToNode(input));
                return Results.LocalRedirect($"/maintenance/platform-finance?month={month}&shopId={shopId}#fee-vouchers");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("登记结果暂未确认，请返回平台财务核对原凭据。", statusCode: 503); }
        }).RequireAuthorization();
    }

    private static async Task<IResult> RecordExpenseAsync(Guid? districtId, HttpContext http, IAntiforgery antiforgery,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
        var state = await workspace.GetAsync();
        if (districtId.HasValue ? !state.IsCommunityCaptain : !state.IsPlatformAdmin) return Results.StatusCode(403);
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (form["Confirmed"] != "true" || !DateOnly.TryParseExact(form["PostingDate"], "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || !long.TryParse(form["BankAccountId"], NumberStyles.None, CultureInfo.InvariantCulture, out var bank)
            || !decimal.TryParse(form["Amount"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            return Results.BadRequest("请核对支出归属、银行流水、日期和金额。");
        var input = new PlatformExpenseInput(districtId?.ToString("D") ?? "hq", date, bank, form["Reference"].ToString(),
            form["Description"].ToString(), amount);
        const string apiPath = "api/platform/responsibility-centers/expenses";
        var month = date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        try
        {
            await client.MaintenanceAsync(districtId.HasValue ? apiPath : apiPath + "/headquarters",
                HttpMethod.Post, JsonSerializer.SerializeToNode(input));
            return Results.LocalRedirect(districtId.HasValue
                ? $"/maintenance/responsibility-centers?month={month}#expenses"
                : $"/maintenance/platform-finance?month={month}#headquarters-expenses");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("登记结果暂未确认，请回到支出凭证核对原流水。", statusCode: 503); }
    }
}
