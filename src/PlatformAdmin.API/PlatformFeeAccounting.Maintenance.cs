using System.Data;
using System.Globalization;
using Dapper;
using eShop.PlatformBilling;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private static async Task<IResult> ChangeBankAsync(long id, PlatformBankAccountChange input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        var label = input.Label?.Trim() ?? "";
        var reason = input.Reason?.Trim() ?? "";
        var rename = input.Action == "rename";
        if ((!rename && input.Action != "disable") || reason.Length is < 2 or > 200 || (rename && label.Length is < 1 or > 80))
            return Results.BadRequest(new { detail = "请填写有效的账户简称和 2 至 200 字的变更原因。" });
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var bank = await db.QuerySingleOrDefaultAsync<PlatformBankAccountStatus>(new CommandDefinition("""
            SELECT id,label,active FROM platform_finance.bank_account
            WHERE id=@id AND account_set_id=1 AND district_id IS NULL FOR UPDATE
            """, new { id }, tx, cancellationToken: ct));
        if (bank is null) return Results.NotFound();
        if (!bank.Active && !rename) return Results.NoContent();
        if (!bank.Active || bank.Label != input.ExpectedLabel)
            return Results.Conflict(new { detail = "账户已变更，请刷新后重新核对。" });
        if (rename && bank.Label == label) return Results.NoContent();
        var args = new { id, oldLabel = bank.Label, label = rename ? label : bank.Label, active = rename, input.Action, reason, actor };
        try
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE platform_finance.bank_account SET label=@label,active=@active WHERE id=@id;
                INSERT INTO platform_finance.bank_account_change(bank_account_id,action,old_label,new_label,reason,actor)
                VALUES (@id,@Action,@oldLabel,@label,@reason,@actor);
                """, args, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { detail = "总部已有该简称的银行账户，请换一个简称。" });
        }
        return Results.NoContent();
    }

    private static async Task<IResult> ExportReconciliationAsync(string month, int? shopId, string format, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period) || shopId is <= 0 || format is not ("csv" or "pdf"))
            return Results.BadRequest();
        const int maxRows = 10000;
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var args = new { period, shopId, offset = 0, limit = maxRows + 1 };
        var scope = "全平台";
        if (shopId.HasValue)
        {
            var shopName = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
                "SELECT name FROM dbo.shop WHERE id=@shopId", args, tx, cancellationToken: ct));
            if (shopName is null) return Results.NotFound();
            scope = $"{shopName}（{shopId.Value}）";
        }
        PlatformFeeAccountingTotals totals;
        PlatformFeeLedgerAccount[] accounts;
        PlatformFeeVoucher[] vouchers;
        using (var data = await db.QueryMultipleAsync(new CommandDefinition(AccountingSql, args, tx, cancellationToken: ct)))
        {
            totals = await data.ReadSingleAsync<PlatformFeeAccountingTotals>();
            accounts = (await data.ReadAsync<PlatformFeeLedgerAccount>()).ToArray();
            vouchers = (await data.ReadAsync<PlatformFeeVoucher>()).ToArray();
        }
        var reversals = (await db.QueryAsync<PlatformFeeReversal>(new CommandDefinition(
            ReversalsSql + " LIMIT @limit", args, tx, cancellationToken: ct))).ToArray();
        if (vouchers.Length + reversals.Length > maxRows)
            return Results.Problem("凭证超过一万笔，请选择单店后导出。", statusCode: 422);
        await tx.CommitAsync(ct);

        var timestamp = DateTimeOffset.UtcNow;
        var balanced = totals.Discrepancies == 0 &&
            totals.LedgerBalance == totals.Outstanding - totals.CustomerCredit + totals.GroupBuyingOutstanding;
        List<object?[]> rows =
        [
            ["导出范围", scope, month, timestamp.ToString("O", CultureInfo.InvariantCulture), null, null],
            ["对账结论", balanced ? "一致" : "有差异", $"差异 {totals.Discrepancies} 笔", $"待归集 {totals.LegacyReceipts} 笔", null, null],
            ["平台收费", "应收／实收／未收", null, totals.Receivable, totals.Received, totals.Outstanding],
            ["集采服务费", "应收／实收／未收", null, totals.GroupBuyingReceivable, totals.GroupBuyingReceived, totals.GroupBuyingOutstanding],
            ["余额", "应收账款／商户贷方", null, totals.LedgerBalance, totals.CustomerCredit, null]
        ];
        foreach (var account in accounts)
            rows.Add(["科目", account.Code, account.Name, "借方／贷方", account.Debit, account.Credit]);
        rows.Add(["科目合计", null, null, "借方／贷方", accounts.Sum(a => a.Debit), accounts.Sum(a => a.Credit)]);
        foreach (var voucher in vouchers)
        {
            var caption = voucher.CampaignId.HasValue
                ? (voucher.Kind == "bill" ? "集采出账" : "集采到账")
                : (voucher.Kind == "bill" ? "出账" : "到账");
            var amount = voucher.Kind == "bill" ? voucher.TransactionFee + voucher.ToolFee + voucher.GroupBuyingFee : voucher.CashAmount;
            rows.Add([caption, $"PFV-{voucher.Id} · {voucher.PostingDate:yyyy-MM-dd}", voucher.ShopName,
                voucher.Reference, voucher.BankLabel, amount]);
        }
        foreach (var reversal in reversals)
            rows.Add(["红冲", $"PFV-{reversal.VoucherId} · {reversal.RecordedAt.ToUniversalTime():yyyy-MM-dd HH:mm} UTC",
                reversal.ShopName, reversal.Reference, reversal.Reason, -(reversal.TransactionFee + reversal.ToolFee)]);

        var report = new ReportDocument("平台财务对账单与凭证清单", month, timestamp,
            ["类别", "项目／凭证", "店铺／科目", "依据／金额", "银行／金额", "金额（元）"], rows.Count, rows, []);
        using var stream = new MemoryStream();
        if (format == "csv") await CsvReportWriter.WriteAsync(stream, report, ct);
        else PdfReportWriter.Write(stream, report, scope, ct, scopeLabel: "范围");
        http.Response.Headers.CacheControl = "no-store";
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.reconciliation_export(month_start,shop_id,format,actor,row_count)
            VALUES (@period,@shopId,@format,@actor,@rowCount)
            """, new { period, shopId, format, actor, rowCount = vouchers.Length + reversals.Length }, cancellationToken: ct));
        return Results.File(stream.ToArray(), format == "csv" ? "text/csv; charset=utf-8" : "application/pdf",
            $"platform-reconciliation-{month}{(shopId.HasValue ? $"-shop-{shopId.Value}" : "")}.{format}");
    }
}
