using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Help;
using eShop.Shop.API;
using CommunityToolkit.Maui.Storage;
using System.Globalization;

namespace eShop.ClientApp.Views;

public sealed class ShopFinanceReportsView : ShopAccountingPage
{
    private readonly Picker _report = new() { ItemsSource = new[] { "总账（科目余额）", "明细账", "试算平衡", "利润表", "资产负债表", "现金流量表", "销售渠道勾稽" }, SelectedIndex = 0, AutomationId = "AccountingReport" };
    private readonly Entry _account = new() { Keyboard = Keyboard.Numeric, AutomationId = "LedgerAccountId" };
    private readonly Entry _auxiliary = new() { AutomationId = "LedgerAuxiliary" };
    private readonly Picker _format = new() { ItemsSource = ShopReportFormat.All.Select(format => format.Label).ToArray(),
        SelectedIndex = 0, AutomationId = "ReportExportFormat" };
    private readonly Label _exportStatus = Text("", "ReportExportStatus");
    private readonly Label _exportPeriod = Text("", "ReportExportPeriod");
    private readonly VerticalStackLayout _exportHelp = new();
    private readonly Button _export;
    private ShopReportFilter _loadedFilter;
    private bool _exporting;

    public ShopFinanceReportsView(ShopRegistrationService service, IShopService direct)
        : base(service, direct, "shop-finance-reports", "核算报表")
    {
        Filters.Children.Add(Field("报表", _report));
        _report.SelectedIndexChanged += (_, _) => SetHelpSection(_report.SelectedIndex == 1 ? "auxiliary" : null);
        Filters.Children.Add(Pair(Field("明细账科目 ID（可选）", _account), Field("明细账辅助核算（可选）", _auxiliary)));
        Filters.Children.Add(Text("明细账限定所选月份。跨期查询请分别查看各月，以保留各期的期初切入。"));
        _export = Action("导出", "ReportExport", ExportAsync);
        Filters.Children.Add(new VerticalStackLayout
        {
            Spacing = 6,
            Children = { Field("导出格式", _format), _exportPeriod, _export, _exportStatus, _exportHelp }
        });
        _report.SelectedIndexChanged += (_, _) => UpdateExport();
        _format.SelectedIndexChanged += (_, _) => UpdateExport();
        MonthInput.TextChanged += (_, _) => UpdateExport();
        _account.TextChanged += (_, _) => UpdateExport();
        _auxiliary.TextChanged += (_, _) => UpdateExport();
        UpdateExport();
    }

    protected override void ResetShop()
    {
        base.ResetShop();
        _loadedFilter = null;
        _exporting = false;
        Filters.IsEnabled = true;
        _exportHelp.Children.Clear();
        _exportPeriod.Text = "";
        _report.SelectedIndex = 0;
        _format.SelectedIndex = 0;
        _account.Text = _auxiliary.Text = "";
        UpdateExport();
    }

    protected override async Task LoadPageAsync(int page, CancellationToken ct)
    {
        _loadedFilter = null;
        _exportPeriod.Text = "";
        UpdateExport();
        if (!OpenMonth(reports: true))
            return;
        var filter = SelectedFilter;
        _exportHelp.Children.Clear();
        AddHelp(_exportHelp, HelpKeys.ReportExport);
        AddHelp(Editor, HelpKeys.ReportAuxiliary);
        var query = Paging(page) + Param("period", Month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        switch (filter.Report)
        {
            case 0:
            case 2:
                var trial = await Get<ShopTrialBalance>(Root + (filter.Report == 0 ? "/account-balances" : "/trial-balance") + query, ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading($"{trial.Period} · {(trial.IsBalanced ? "借贷平衡" : "借贷不平")}"));
                Rows.Children.Add(Text($"期初 借 {Money(trial.OpeningDebit)} / 贷 {Money(trial.OpeningCredit)} · 本期 借 {Money(trial.Debit)} / 贷 {Money(trial.Credit)} · 期末 借 {Money(trial.ClosingDebit)} / 贷 {Money(trial.ClosingCredit)}", "AccountingTrialTotals"));
                foreach (var row in trial.Items)
                    AddAccount(row.AccountId, $"{row.AccountCode} {row.Name} · 期初 {Money(row.OpeningDebit)}/{Money(row.OpeningCredit)} · 本期 {Money(row.Debit)}/{Money(row.Credit)} · 期末 {Money(row.ClosingDebit)}/{Money(row.ClosingCredit)}");
                PageResult(page, trial.Total);
                break;
            case 1:
                await LoadLedger(page, filter, ct);
                break;
            case 3:
                var income = await Get<ShopIncomeStatement>(Root + "/income-statement" + query, ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading($"{income.Period} 利润表"));
                Rows.Children.Add(Text($"收入 {Money(income.Revenue)} · 成本 {Money(income.Cost)} · 费用 {Money(income.Expenses)} · 净利润 {Money(income.NetIncome)}", "AccountingIncomeTotals"));
                RenderStatement(income.Items, page, income.Total);
                break;
            case 4:
                var balance = await Get<ShopBalanceSheet>(Root + "/balance-sheet" + query, ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading($"{balance.Period} · {(balance.IsBalanced ? "资产负债表平衡" : "资产负债表不平")}"));
                Rows.Children.Add(Text($"资产 {Money(balance.Assets)} · 负债 {Money(balance.Liabilities)} · 所有者权益 {Money(balance.Equity)}（未计利润 {Money(balance.EquityBeforeProfit)}、累计利润 {Money(balance.AccumulatedProfit)}）", "AccountingBalanceTotals"));
                RenderStatement(balance.Items, page, balance.Total);
                break;
            case 5:
                var cash = await Get<ShopCashFlowStatement>(Root + "/cash-flow" + query, ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading($"{cash.Period} 现金流量表"));
                Rows.Children.Add(Text($"期初 {Money(cash.Opening)} · 流入 {Money(cash.Inflows)} · 流出 {Money(cash.Outflows)} · 净额 {Money(cash.NetFlow)} · 期末 {Money(cash.Closing)}", "AccountingCashTotals"));
                Rows.Children.Add(Text($"经营 {Money(cash.OperatingNet)} · 投资 {Money(cash.InvestingNet)} · 筹资 {Money(cash.FinancingNet)} · 未分类 {Money(cash.UnclassifiedNet)}", "AccountingCashUnclassified"));
                foreach (var row in cash.Items)
                    Rows.Children.Add(Text($"{(row.Category == "Unclassified" ? "未分类" : row.Category)} · {row.SourceType} · 流入 {Money(row.Inflows)} · 流出 {Money(row.Outflows)}"));
                PageResult(page, cash.Total);
                break;
            case 6:
                if (FeatureVersion < 17)
                {
                    Message("店铺尚未启用销售渠道报表。");
                    return;
                }
                var channels = await Get<ShopSalesChannelRow[]>(Root + "/sales-channels" + query, ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading("销售渠道勾稽"));
                foreach (var channel in channels)
                    Rows.Children.Add(Text($"{(channel.Channel == "InStore" ? "门店零售" : "平台订单")}\n"
                        + $"净收入 {Money(channel.Revenue)} · 净成本 {MoneyOrMissing(channel.Cost)} · 毛利 {MoneyOrMissing(channel.GrossProfit)}\n"
                        + $"资金流入 {Money(channel.Inflows)} · 流出 {Money(channel.Outflows)}\n"
                        + $"销售凭证借方 {Money(channel.VoucherDebit)} · 贷方 {Money(channel.VoucherCredit)}",
                        $"AccountingChannel{channel.Channel}"));
                PageResult(page, channels.Length);
                return;
        }
        var period = await ReadPeriod(ct);
        ct.ThrowIfCancellationRequested();
        SetHelpPeriod(period?.Status);
        _exportPeriod.Text = period?.Status == 1 ? "期间已结账 · 可导出" : PeriodLabel(period);
        _loadedFilter = filter;
        UpdateExport();
    }

    private ShopReportFilter SelectedFilter => new(_report.SelectedIndex, Clean(MonthInput),
        _report.SelectedIndex == 1 ? Clean(_account) : null, _report.SelectedIndex == 1 ? Clean(_auxiliary) : null);

    private void UpdateExport()
    {
        var ready = _loadedFilter is not null && _loadedFilter == SelectedFilter;
        _export.IsEnabled = ShopReportFilter.CanExport(Role, FeatureVersion) && ready && !_exporting &&
            _format.SelectedIndex >= 0;
        _export.Text = _exporting ? "正在生成…" : "导出";
        _exportStatus.Text = _report.SelectedIndex == 6 ? "销售渠道勾稽可在此查询。" : ready ? "" : "请先查询当前报表和筛选条件，再导出。";
    }

    private async Task ExportAsync(CancellationToken ct)
    {
        if (!_export.IsEnabled || _loadedFilter is not { } filter)
            return;
        var format = ShopReportFormat.All[_format.SelectedIndex];
        _exporting = true;
        Filters.IsEnabled = false;
        UpdateExport();
        try
        {
            using var download = await DownloadReport(filter, format, ct);
            ct.ThrowIfCancellationRequested();
            _export.Text = "正在保存…";
            var saved = await FileSaver.Default.SaveAsync(download.FileName, download.Content, ct);
            ct.ThrowIfCancellationRequested();
            if (saved.IsSuccessful)
                Message("报表已保存。");
            else if (saved.Exception is OperationCanceledException)
                Message("已取消保存。");
            else
                throw new HelpValidationException(HelpKeys.ReportSaveFailed, "报表保存失败，请检查目标文件夹和可用空间。");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _exporting = false;
                Filters.IsEnabled = true;
                UpdateExport();
            }
        }
    }

    private void AddAccount(long id, string description)
    {
        Rows.Children.Add(Action(description, "AccountingLedgerDrill", ct =>
        {
            _account.Text = Number(id);
            _auxiliary.Text = "";
            _report.SelectedIndex = 1;
            return RefreshAsync(ct);
        }));
    }

    private void RenderStatement(ShopStatementRow[] rows, int page, int total)
    {
        foreach (var row in rows)
            AddAccount(row.AccountId, $"{row.AccountCode} {row.Name} · {Money(row.Amount)}");
        PageResult(page, total);
    }

    private async Task LoadLedger(int page, ShopReportFilter filter, CancellationToken ct)
    {
        var account = filter.Account;
        if (account is not null && (!long.TryParse(account, out var id) || id <= 0))
            throw new FormatException("科目 ID 应为正整数。");
        var result = await Get<ShopLedgerPage>(Root + "/ledger" + Paging(page) + Param("from", Iso(Month)) +
            Param("to", Iso(End)) + filter.LedgerFilters, ct);
        ct.ThrowIfCancellationRequested();
        Rows.Children.Add(Heading($"{result.From} 至 {result.To} · 明细账"));
        Rows.Children.Add(Text($"期初 {Money(result.Opening)} · 借 {Money(result.Debit)} · 贷 {Money(result.Credit)} · 期末 {Money(result.Closing)}"));
        foreach (var line in result.Items)
            Rows.Children.Add(Action($"{line.VoucherDate} · {line.VoucherNumber} · {line.AccountCode} {line.AccountName} · 借 {Money(line.Debit)} · 贷 {Money(line.Credit)} · 余额 {Money(line.Balance)}", "AccountingVoucherDrill", async token =>
            {
                var voucher = await Get<ShopVoucherDetail>($"{Root}/vouchers/{line.VoucherKey}", token);
                token.ThrowIfCancellationRequested();
                RenderVoucher(voucher);
                await ShowDetailAsync(token);
            }));
        PageResult(page, result.Total);
    }
}
