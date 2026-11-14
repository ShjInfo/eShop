using System.Globalization;
using Dapper;
using Npgsql;
using static eShop.Shop.API.ShopLedger;

namespace eShop.Shop.API;

internal static class ShopReportExport
{
    internal const int MaximumRows = 100_000;

    internal static void CheckRowCount(long count)
    {
        if (count > MaximumRows)
            throw new ShopOperationException("导出超过 100,000 行，请缩小日期范围或筛选科目。", 409, "export_too_large");
    }

    internal static async Task<ReportDocument> BuildAsync(NpgsqlConnection db, string report, string? period,
        DateOnly? from, DateOnly? to, long? accountId, string? auxiliary, DateTimeOffset generated, CancellationToken ct)
    {
        if (report != "ledger" && (from is not null || to is not null || accountId is not null || auxiliary is not null))
            throw ShopProcurement.Invalid("只有明细账支持日期范围、科目和辅助核算筛选。");

        if (report == "ledger" && period is null)
        {
            if (from is null || to is null)
                throw ShopProcurement.Invalid("明细账请同时提供开始和结束日期，或选择会计期间。");
            return Ledger(await LedgerAsync(db, accountId, from.Value, to.Value, auxiliary, 0, MaximumRows, ct, exporting: true), generated);
        }

        if (from is not null || to is not null)
            throw ShopProcurement.Invalid("会计期间和日期范围只能选择一项。");
        if (!DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw ShopProcurement.Invalid("期间请使用 YYYY-MM。");
        var month = await MonthAsync(db, period, ct);
        if (!await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS (SELECT 1 FROM dbo.AccountingPeriod WHERE Year=@Year AND Month=@MonthNumber)
            """, month, null, ct)))
            throw new ShopOperationException("会计期间不存在。", 404, "period_not_found");

        return report switch
        {
            "trial-balance" => Trial(await TrialAsync(db, month, 0, MaximumRows, ct, exporting: true), generated),
            "income-statement" => Income(await ShopReports.IncomeAsync(db, month, 0, MaximumRows, ct, exporting: true), generated),
            "balance-sheet" => Balance(await ShopReports.BalanceSheetAsync(db, month, 0, MaximumRows, ct, exporting: true), generated),
            "cash-flow" => CashFlow(await ShopReports.CashFlowAsync(db, month, 0, MaximumRows, ct, exporting: true), generated),
            "ledger" => Ledger(await LedgerAsync(db, accountId, month.From, month.To, auxiliary, 0, MaximumRows, ct, exporting: true),
                generated, month.Key),
            _ => throw ShopProcurement.Invalid("不支持的报表类型。")
        };
    }

    private static ReportDocument Trial(ShopTrialBalance result, DateTimeOffset generated) =>
        new("试算平衡表", result.Period, generated,
            ["期间", "科目编码", "科目名称", "期初借方", "期初贷方", "本期借方", "本期贷方", "期末借方", "期末贷方"],
            result.Total, result.Items.Select(row => new object?[] { result.Period, row.AccountCode, row.Name,
                row.OpeningDebit, row.OpeningCredit, row.Debit, row.Credit, row.ClosingDebit, row.ClosingCredit }),
            [new("期初借方", result.OpeningDebit), new("期初贷方", result.OpeningCredit),
             new("本期借方", result.Debit), new("本期贷方", result.Credit),
             new("期末借方", result.ClosingDebit), new("期末贷方", result.ClosingCredit)]);

    private static ReportDocument Income(ShopIncomeStatement result, DateTimeOffset generated) =>
        Statement("利润表", result.Period, generated, result.Total, result.Items,
            [new("收入", result.Revenue), new("成本", result.Cost), new("费用", result.Expenses), new("净利润", result.NetIncome)]);

    private static ReportDocument Balance(ShopBalanceSheet result, DateTimeOffset generated) =>
        Statement("资产负债表", result.Period, generated, result.Total, result.Items,
            [new("资产", result.Assets), new("负债", result.Liabilities), new("未计利润的权益", result.EquityBeforeProfit),
             new("累计利润", result.AccumulatedProfit), new("所有者权益", result.Equity)]);

    private static ReportDocument Statement(string title, string period, DateTimeOffset generated,
        int count, ShopStatementRow[] items, ReportTotal[] totals) =>
        new(title, period, generated, ["期间", "科目编码", "科目名称", "金额"], count,
            items.Select(row => new object?[] { period, row.AccountCode, row.Name, row.Amount }), totals);

    private static ReportDocument CashFlow(ShopCashFlowStatement result, DateTimeOffset generated) =>
        new("现金流量表", result.Period, generated, ["期间", "类别", "来源", "流入", "流出"], result.Total,
            result.Items.Select(row => new object?[] { result.Period, row.Category == "Unclassified" ? "未分类" : row.Category,
                row.SourceType, row.Inflows, row.Outflows }),
            [new("期初", result.Opening), new("流入", result.Inflows), new("流出", result.Outflows), new("净额", result.NetFlow),
             new("期末", result.Closing), new("经营净额", result.OperatingNet), new("投资净额", result.InvestingNet),
             new("筹资净额", result.FinancingNet), new("未分类净额", result.UnclassifiedNet)]);

    private static ReportDocument Ledger(ShopLedgerPage result, DateTimeOffset generated, string? period = null) =>
        new("明细账", period ?? $"{result.From}_{result.To}", generated,
            ["日期", "凭证编号", "科目编码", "科目名称", "辅助核算", "借方", "贷方", "余额"], (int)result.Total,
            result.Items.Select(row => new object?[] { row.VoucherDate, row.VoucherNumber, row.AccountCode,
                row.AccountName, row.AuxiliaryKey, row.Debit, row.Credit, row.Balance }),
            [new("期初", result.Opening), new("借方", result.Debit), new("贷方", result.Credit), new("期末", result.Closing)]);
}
