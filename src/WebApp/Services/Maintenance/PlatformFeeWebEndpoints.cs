using System.Globalization;
using System.Text.Json;
using eShop.PlatformBilling;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Maintenance;

internal static partial class PlatformFeeWebEndpoints
{
    private const string FinanceRoot = "/maintenance/platform-finance";
    private static bool CanFinance(WebWorkspace state) => state.IsPlatformAdmin || state.IsPlatformFinance;

    internal static void MapPlatformFeeWeb(this WebApplication app)
    {
        app.MapPost("/maintenance/platform-finance/funds/{operation}", FundsFormAsync).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/fund-operations/post", FundsOperationFormAsync).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/ledger/adjustments", PeriodAdjustmentFormAsync).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/ledger/period/change", LedgerPeriodFormAsync).RequireAuthorization();
        app.MapGet("/maintenance/platform-finance/ledger/period/archive/{version:int}", LedgerArchiveAsync).RequireAuthorization();
        app.MapGet("/maintenance/platform-finance/statements/export", StatementsExportAsync).RequireAuthorization();
        app.MapGet("/maintenance/platform-finance/settlement-cycle/export", SettlementCycleExportAsync).RequireAuthorization();
        app.MapGet("/maintenance/platform-finance/investor-package/export", InvestorPackageExportAsync).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/investor-package/approve", InvestorPackageApproveAsync).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/investor-package/disclosure", InvestorPackageDisclosureAsync).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/journal/{operation}", JournalFormAsync).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/journal/guidance", async (HttpContext http,
            IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
                var form = await http.Request.ReadFormAsync(http.RequestAborted);
                var question = form["Question"].ToString().Trim();
                if (!Guid.TryParse(form["Token"], out var id) || id == Guid.Empty ||
                    !DateOnly.TryParseExact(form["PostingDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
                    question.Length is < 1 or > 500)
                    return Results.Problem("请核对凭证日期，并描述 500 字以内的实际业务。", statusCode: 400);
                var input = new PlatformVoucherAiQuestion(id, day, question);
                var answer = await client.MaintenanceAsync("api/platform/fee-report/accounting/journal/guidance",
                    HttpMethod.Post, JsonSerializer.SerializeToNode(input));
                return Results.Ok(new { answer, token = Guid.NewGuid() });
            }
            catch (AntiforgeryValidationException) { return Results.Problem("页面已过期，请刷新。", statusCode: 400); }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("指导结果暂未确认，后台已开始的分析可能完成并计量。", statusCode: 503); }
        }).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/journal/recognize", async (HttpContext http,
            IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新。"); }
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form.Files.GetFile("Image") is not { Length: > 0 and <= 2097152 } file)
                return Results.BadRequest("请选择 2 MB 以内的 PNG 或 JPEG 图片。");
            try
            {
                var attachment = await ReadJournalUploadAsync(file, http.RequestAborted);
                var result = await client.MaintenanceAsync("api/platform/fee-report/accounting/journal/recognize",
                    HttpMethod.Post, JsonSerializer.SerializeToNode(attachment));
                http.Response.Headers.CacheControl = "no-store";
                return Results.Json(result);
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        }).RequireAuthorization();
        app.MapGet("/maintenance/platform-finance/journal/{id:guid}/evidence/{key:guid}", async (Guid id, Guid key,
            bool? preview, HttpContext http, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
            try
            {
                var (bytes, mime) = await client.MaintenanceFileAsync($"api/platform/fee-report/accounting/journal/{id}/evidence/{key}");
                var extension = mime switch { "application/pdf" => "pdf", "image/png" => "png", "image/jpeg" => "jpg", _ => null };
                if (extension is null) return Results.StatusCode(502);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                return Results.File(bytes, mime, preview == true && mime.StartsWith("image/", StringComparison.Ordinal) ? null : $"PGV-{id}-{key}.{extension}");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        }).RequireAuthorization();
        app.MapGet("/maintenance/platform-finance/journal/{id:guid}/attachment", async (Guid id,
            HttpContext http, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
            try
            {
                var (bytes, mime) = await client.MaintenanceFileAsync($"api/platform/fee-report/accounting/journal/{id}/attachment");
                var extension = mime switch { "application/pdf" => "pdf", "image/png" => "png", "image/jpeg" => "jpg", _ => null };
                if (extension is null) return Results.StatusCode(502);
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(bytes, mime, $"PGV-{id}.{extension}");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        }).RequireAuthorization();
        app.MapPost("/maintenance/platform-finance/bank-accounts/{id:long}", async (long id, HttpContext http,
            IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form["Confirmed"] != "true") return Results.BadRequest("请核对账户和变更原因后确认。");
            var input = new PlatformBankAccountChange(form["Action"].ToString(), form["ExpectedLabel"].ToString(),
                form["Label"].ToString(), form["Reason"].ToString());
            try
            {
                await client.MaintenanceAsync($"api/platform/fee-report/accounting/bank-accounts/{id}",
                    HttpMethod.Post, JsonSerializer.SerializeToNode(input));
                return Results.LocalRedirect($"{FinanceRoot}/books#book-bank");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("账户变更结果暂未确认，请返回建账页核对。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/reconciliation-export", async (HttpContext http,
            IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新导出。"); }
            if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var month = form["Month"].ToString();
            var format = form["Format"].ToString();
            var shop = form["ShopId"].ToString();
            if (format is not ("csv" or "pdf") || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                (shop.Length > 0 && (!int.TryParse(shop, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)))
                return Results.BadRequest("月份、店铺或导出格式无效。");
            var query = $"month={month}&format={format}" + (shop.Length > 0 ? $"&shopId={shop}" : "");
            try
            {
                var (bytes, mime) = await client.MaintenanceFileAsync($"api/platform/fee-report/accounting/export?{query}", HttpMethod.Post);
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(bytes, mime, $"platform-reconciliation-{month}{(shop.Length > 0 ? $"-shop-{shop}" : "")}.{format}");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("对账导出暂不可用，请稍后重试。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/expenses",
            (HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
                RecordExpenseAsync(null, http, antiforgery, workspace, client)).WithOrder(-1).RequireAuthorization();

        app.MapPost("/maintenance/responsibility-centers/{districtId:guid}/expenses",
            (Guid districtId, HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
                RecordExpenseAsync(districtId, http, antiforgery, workspace, client)).RequireAuthorization();

        app.MapPost("/maintenance/responsibility-centers/{districtId:guid}/payables", async (Guid districtId,
            HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!(await workspace.GetAsync()).IsCommunityCaptain) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var month = form["Month"].ToString();
            var action = form["Action"].ToString();
            if (form["Confirmed"] != "true" || action is not ("confirm" or "pay") ||
                !Guid.TryParse(form["Id"], out var id) ||
                !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                !DateOnly.TryParseExact(form["PostingDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                !decimal.TryParse(form["Amount"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
                return Results.BadRequest("请核对凭证日期、金额和原单后确认。");
            Guid? original = null;
            long? bank = null;
            if (action == "pay")
            {
                var number = form["OriginalVoucher"].ToString().Trim();
                if (number.StartsWith("PGV-", StringComparison.OrdinalIgnoreCase)) number = number[4..];
                if (!Guid.TryParse(number, out var posted) || !long.TryParse(form["BankAccountId"], out var account))
                    return Results.BadRequest("请填写原应付凭证编号和本区付款账户。");
                original = posted;
                bank = account;
            }
            try
            {
                await client.MaintenanceAsync($"api/platform/responsibility-centers/{districtId:D}/payables", HttpMethod.Post,
                    JsonSerializer.SerializeToNode(new PlatformDistrictPayableInput(id, date, form["Reference"].ToString(),
                        form["Supplier"].ToString(), form["Description"].ToString(), amount, original, bank)));
                return Results.LocalRedirect($"/maintenance/responsibility-centers?month={month}#payable-vouchers");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("应付登记结果暂未确认，请返回小区财务核对。", statusCode: 503); }
        }).RequireAuthorization();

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
            if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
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
            var originalBillId = long.TryParse(form["OriginalBillId"], NumberStyles.None, CultureInfo.InvariantCulture,
                out var original) ? original : (long?)null;
            var input = new PlatformFeeCommand(action, form["Reference"].ToString(), tool, amount, receiptDate, bankAccountId,
                originalBillId, form["Reason"].ToString());
            var key = period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            try
            {
                await client.MaintenanceAsync($"api/platform/fee-report/{key}/{shop}", HttpMethod.Post, JsonSerializer.SerializeToNode(input));
                return Results.LocalRedirect(action == "receipt"
                    ? $"{FinanceRoot}/receipts?month={key}&shopId={shop}#receipts"
                    : $"{FinanceRoot}/billing?month={key}&district={district}&shopId={shop}#fee-record");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("登记结果暂未确认，请返回收费办理核对原凭据。", statusCode: 503); }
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
                return Results.LocalRedirect($"{FinanceRoot}/books#book-opening");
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
                return Results.LocalRedirect(string.IsNullOrWhiteSpace(input.BankLabel)
                    ? $"{FinanceRoot}/books#book-subject" : $"{FinanceRoot}/books#book-bank");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("登记结果暂未确认，请返回建账与期初核对。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/group-buying/{campaignId:long}/{shopId:int}/receipt", async (
            long campaignId, int shopId, HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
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
                return Results.LocalRedirect($"{FinanceRoot}/receipts?month={month}&shopId={shopId}#group-buying");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("登记结果暂未确认，请返回收款与核销核对原凭据。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/bills/{month}/{shopId:int}/reverse", async (string month, int shopId,
            HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!CanFinance(await workspace.GetAsync())) return Results.Forbid();
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var period))
                return Results.BadRequest("账单月份无效。");
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form["Confirmed"] != "true") return Results.BadRequest("请核对红冲原因后确认。");
            var key = period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            try
            {
                await client.MaintenanceAsync($"api/platform/fee-report/accounting/bills/{key}/{shopId}/reverse", HttpMethod.Post,
                    JsonSerializer.SerializeToNode(new PlatformFeeReversalRequest(form["Reason"].ToString())));
                return Results.LocalRedirect($"{FinanceRoot}/billing?month={key}&shopId={shopId}"
                    + (Guid.TryParse(form["District"], out var district) ? $"&district={district:D}" : "") + "#fee-record");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("红冲结果暂未确认，请返回收费与出账核对原账单。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/legacy-receipts/{voucherId:long}/allocate", async (long voucherId,            HttpContext http, IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            // Old receipts are reclassified into a bank account by the platform owner only.
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var month = form["Month"].ToString();
            if (form["Confirmed"] != "true"
                || !DateOnly.TryParseExact(form["ValueDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var valueDate)
                || !long.TryParse(form["BankAccountId"], NumberStyles.None, CultureInfo.InvariantCulture, out var bankId))
                return Results.BadRequest("请核对银行账户、入账日期和归集依据。");
            try
            {
                await client.MaintenanceAsync($"api/platform/fee-report/accounting/legacy-receipts/{voucherId}/allocate", HttpMethod.Post,
                    JsonSerializer.SerializeToNode(new PlatformLegacyReceiptAllocation(bankId, valueDate, form["Reason"].ToString())));
                return Results.LocalRedirect($"{FinanceRoot}/receipts?month={month}#legacy");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("归集结果暂未确认，请返回收款与核销核对原凭据。", statusCode: 503); }
        }).RequireAuthorization();

        app.MapPost("/maintenance/platform-finance/close/{operation}", async (string operation, HttpContext http,
            IAntiforgery antiforgery, WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重新核对。"); }
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var month = form["Month"].ToString();
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || form["Confirmed"] != "true")
                return Results.BadRequest("请核对账本月份并确认操作。");

            var sourceReference = form["SourceReference"].ToString().Trim();
            object input;
            var path = operation;
            switch (operation)
            {
                case "import":
                    var rows = form["Lines"].ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (rows.Length is 0 or > 10000 || sourceReference.Length is 0 or > 200)
                        return Results.BadRequest("请填写来源批次及 1 至 10000 行损益明细。");
                    var lines = new List<object>(rows.Length);
                    foreach (var row in rows)
                    {
                        var fields = row.Split(',', StringSplitOptions.TrimEntries);
                        if (fields.Length != 2 || fields[0] is not ("收入" or "成本")
                            || !decimal.TryParse(fields[1], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                                CultureInfo.InvariantCulture, out var amount)
                            || decimal.Round(amount, 2) != amount || amount is <= -100000000000000m or >= 100000000000000m)
                            return Results.BadRequest($"第 {lines.Count + 1} 行无效，请按“收入,金额”或“成本,金额”填写。");
                        lines.Add(new { category = fields[0] == "收入" ? "revenue" : "cost", amount });
                    }
                    path = "lines/import";
                    input = new { month, sourceReference, lines };
                    break;
                case "close":
                    if (sourceReference.Length is 0 or > 200
                        || !int.TryParse(form["CoveredShops"], NumberStyles.None, CultureInfo.InvariantCulture, out var coveredShops)
                        || !int.TryParse(form["EligibleShops"], NumberStyles.None, CultureInfo.InvariantCulture, out var eligibleShops)
                        || coveredShops > eligibleShops
                        || !decimal.TryParse(form["FeePercent"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
                        || rate is < 0 or > 3 || decimal.Round(rate, 4) != rate)
                        return Results.BadRequest("请核对来源批次、覆盖店铺数、应覆盖店铺数和服务费率。");
                    input = new { month, sourceReference, coveredShops, eligibleShops, serviceFeeRate = rate / 100 };
                    break;
                case "publish":
                    input = new { month };
                    break;
                case "reopen":
                    var reason = form["Reason"].ToString().Trim();
                    if (reason.Length is 0 or > 1000) return Results.BadRequest("请填写重开原因。");
                    input = new { month, reason };
                    break;
                default:
                    return Results.NotFound();
            }
            try
            {
                await client.MaintenanceAsync($"api/governance/ledger/{path}", HttpMethod.Post, JsonSerializer.SerializeToNode(input));
                return Results.LocalRedirect($"{FinanceRoot}/close?month={month}");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("办理结果暂未确认，请刷新月结状态后核对。", statusCode: 503); }
        }).RequireAuthorization();

        // Published ledger downloads use the signed-in administrator session, never an anonymous API URL.
        app.MapGet("/maintenance/platform-finance/ledger-export", async (string month, string format,
            WebWorkspaceContext workspace, WebStoreClient client) =>
        {
            if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
            if (format is not ("csv" or "pdf") || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                return Results.BadRequest();
            try
            {
                var (bytes, mime) = await client.MaintenanceFileAsync(
                    $"api/governance/ledger/export?month={Uri.EscapeDataString(month)}&format={format}");
                return Results.File(bytes, mime, $"platform-ledger-{month}.{format}");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("账本导出暂不可用，请稍后重试。", statusCode: 503); }
        }).RequireAuthorization();
    }

    private static async Task<IResult> JournalFormAsync(string operation, HttpContext http, IAntiforgery antiforgery,
        WebWorkspaceContext workspace, WebStoreClient client)
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重试。"); }
        if (!(await workspace.GetAsync()).IsPlatformAdmin) return Results.Forbid();
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!Guid.TryParse(form["Id"], out var id) || !DateOnly.TryParseExact(form["PostingDate"], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var postingDate)) return Results.BadRequest("凭证编号或日期无效。");
        const string api = "api/platform/fee-report/accounting/journal";
        object input;
        var path = api;
        if (operation == "reverse")
        {
            path += $"/{id}/reverse";
            if (!Guid.TryParse(form["ReversalId"], out var reversal)) return Results.BadRequest();
            input = new PlatformJournalReversal(reversal, postingDate, form["Reason"].ToString());
        }
        else if (operation == "save")
        {
            if (!int.TryParse(form["Revision"], out var revision)) return Results.BadRequest();
            List<PlatformJournalLine> lines = [];
            List<PlatformJournalEvidenceUpload> evidence = [];
            List<Guid> removedEvidence = [];
            if (form["EvidenceUpload"].Count > 5 || form["EvidenceRemove"].Count > 5)
                return Results.BadRequest("每张凭证最多五份凭据。");
            foreach (var item in form["EvidenceRemove"])
            {
                if (!Guid.TryParse(item, out var removedKey)) return Results.BadRequest("凭据编号无效。");
                removedEvidence.Add(removedKey);
            }
            foreach (var item in form["EvidenceUpload"])
            {
                var parts = item?.Split(':');
                if (parts is not { Length: 2 } || !Guid.TryParse(parts[0], out var key) || key == Guid.Empty ||
                    !Guid.TryParse(parts[1], out var scope) ||
                    form.Files.GetFile($"EvidenceUpload-{key:D}") is not { Length: > 0 and <= 2097152 } uploadFile)
                    return Results.BadRequest("凭据无效或超过 2 MB。");
                var fileData = await ReadJournalUploadAsync(uploadFile, http.RequestAborted);
                evidence.Add(new(key, fileData.Name, fileData.Content, scope));
            }
            for (var index = 0; index < 50; index++)
            {
                var code = form[$"Account{index}"].ToString().Trim();
                var auxiliary = form[$"Auxiliary{index}"].ToString().Trim();
                var note = form[$"PaymentNote{index}"].ToString().Trim();
                var bank = form[$"Bank{index}"].ToString();
                var debit = form[$"Debit{index}"].ToString();
                var credit = form[$"Credit{index}"].ToString();
                var upload = form.Files.GetFile($"EvidenceFile{index}");
                var existingKey = form[$"EvidenceKey{index}"].ToString();
                if (code.Length + auxiliary.Length + note.Length + bank.Length + debit.Length + credit.Length == 0 &&
                    upload is not { Length: > 0 } && existingKey.Length == 0) continue;
                if (!TryJournalAmount(debit, out var dr) || !TryJournalAmount(credit, out var cr))
                    return Results.BadRequest($"第 {index + 1} 行金额无效。");
                long? bankId = null;
                if (bank.Length > 0)
                {
                    if (!long.TryParse(bank, out var accountId)) return Results.BadRequest("银行账户编号无效。");
                    bankId = accountId;
                }
                Guid? evidenceKey = null;
                if (existingKey.Length > 0)
                {
                    if (!Guid.TryParse(existingKey, out var parsedKey) || parsedKey == Guid.Empty)
                        return Results.BadRequest("分录附件编号无效。");
                    evidenceKey = parsedKey;
                }
                if (upload is { Length: > 0 })
                {
                    if (upload.Length > 2097152 || evidence.Count >= 5)
                        return Results.BadRequest("最多上传五份凭据，每份不得超过 2 MB。");
                    var fileData = await ReadJournalUploadAsync(upload, http.RequestAborted);
                    if (form[$"EvidenceScope{index}"] == "voucher")
                        evidence.Add(new(Guid.Empty, fileData.Name, fileData.Content));
                    else
                    {
                        evidenceKey ??= Guid.NewGuid();
                        evidence.Add(new(evidenceKey.Value, fileData.Name, fileData.Content));
                    }
                }
                lines.Add(new(code, auxiliary, bankId, dr, cr, note.Length == 0 ? null : note, evidenceKey));
            }
            PlatformJournalAttachment? attachment = null;
            if (form.Files.GetFile("Attachment") is { Length: > 0 } file)
            {
                if (file.Length > 2097152) return Results.BadRequest("凭证附件不得超过 2 MB。");
                using var buffer = new MemoryStream((int)file.Length);
                await file.CopyToAsync(buffer, http.RequestAborted);
                attachment = new(Path.GetFileName(file.FileName), buffer.ToArray());
            }
            Guid? settlesVoucher = null;
            if (!string.IsNullOrWhiteSpace(form["SettlesVoucher"]))
            {
                var original = form["SettlesVoucher"].ToString().Trim();
                if (original.StartsWith("PGV-", StringComparison.OrdinalIgnoreCase)) original = original[4..];
                if (!Guid.TryParse(original, out var originalId) || originalId == Guid.Empty)
                    return Results.BadRequest("原应收凭证编号无效。");
                settlesVoucher = originalId;
            }
            input = new PlatformJournalInput(id, revision, postingDate, form["Summary"].ToString(),
                form["SourceReference"].ToString(), lines.ToArray(), form["Submit"] == "post", attachment, settlesVoucher,
                evidence.ToArray(), removedEvidence.ToArray(), form["RemoveLegacyAttachment"] == "true");
        }
        else return Results.NotFound();
        try
        {
            await client.MaintenanceAsync(path, HttpMethod.Post, JsonSerializer.SerializeToNode(input));
            return Results.LocalRedirect($"{FinanceRoot}/journal?month={postingDate:yyyy-MM}");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("凭证结果暂未确认，请返回凭证列表核对。", statusCode: 503); }
    }

    private static async Task<PlatformJournalAttachment> ReadJournalUploadAsync(IFormFile file, CancellationToken ct)
    {
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        return new(Path.GetFileName(file.FileName), buffer.ToArray());
    }

    private static bool TryJournalAmount(string value, out decimal amount) =>
        decimal.TryParse(value.Length == 0 ? "0" : value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);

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
                : $"{FinanceRoot}/expenses?month={month}#headquarters");
        }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { return Results.Problem("登记结果暂未确认，请回到支出凭证核对原流水。", statusCode: 503); }
    }
}
