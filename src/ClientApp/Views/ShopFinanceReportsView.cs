using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed class ShopFinanceReportsView : ShopAccountingPage
{
    private readonly Picker _report = new() { ItemsSource = new[] { "总账（科目余额）", "明细账", "试算平衡", "利润表", "资产负债表", "现金流量表", "销售渠道勾稽" }, SelectedIndex = 0, AutomationId = "AccountingReport" };
    private readonly Entry _auxiliary = new() { AutomationId = "LedgerAuxiliary", MaxLength = 200 };
    private readonly DatePicker _from = new() { Format = "yyyy-MM-dd", AutomationId = "LedgerFrom" };
    private readonly DatePicker _to = new() { Format = "yyyy-MM-dd", AutomationId = "LedgerTo" };
    private readonly View _monthField;
    private readonly View _ledgerFields;
    private readonly Button _accountButton;
    private readonly Button _print;
    private long? _accountId;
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
        _monthField = (View)Filters.Children[0];
        Filters.Children.Add(AccountingField("报表", _report));
        _accountButton = Action("全部科目", "LedgerAccountPicker", ChooseLedgerAccountAsync);
        _ledgerFields = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                AccountingField("科目", _accountButton), AccountingField("开始日期", _from), AccountingField("结束日期", _to),
                AccountingField("辅助核算（可选）", _auxiliary)
            }
        };
        Filters.Children.Add(_ledgerFields);
        _export = Action("导出", "ReportExport", ct => ExportAsync(preview: false, ct));
        _print = Action("打印／预览 PDF", "LedgerPreviewPdf", ct => ExportAsync(preview: true, ct));
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { _export, _print } };
        Filters.Children.Add(new VerticalStackLayout
        {
            Spacing = 6,
            Children = { AccountingField("导出格式", _format), _exportPeriod, actions, _exportStatus, _exportHelp }
        });
        _report.SelectedIndexChanged += (_, _) => UpdateReportFields();
        _format.SelectedIndexChanged += (_, _) => UpdateExport();
        MonthInput.TextChanged += (_, _) => UpdateExport();
        _from.DateSelected += (_, _) => UpdateExport();
        _to.DateSelected += (_, _) => UpdateExport();
        _auxiliary.TextChanged += (_, _) => UpdateExport();
        ResetLedgerDates();
        UpdateReportFields();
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
        _auxiliary.Text = "";
        SetLedgerAccount(null, "全部科目");
        ResetLedgerDates();
        UpdateReportFields();
    }

    protected override void OnQueryRequested() => _loadedFilter = null;

    protected override async Task LoadPageAsync(int page, CancellationToken ct)
    {
        var filter = _loadedFilter ?? SelectedFilter;
        _loadedFilter = null;
        _exportPeriod.Text = "";
        UpdateExport();
        if (!OpenMonth(reports: true, requireMonth: false))
            return;
        _exportHelp.Children.Clear();
        AddHelp(_exportHelp, HelpKeys.ReportExport);
        AddHelp(Editor, HelpKeys.ReportAuxiliary);
        var month = filter.Report == 1 ? default : ParseDate(filter.Period + "-01", "会计期间格式应为 YYYY-MM。");
        var query = Paging(page) + Param("period", filter.Period);
        switch (filter.Report)
        {
            case 0:
            case 2:
                var trial = await Get<ShopTrialBalance>(Root + (filter.Report == 0 ? "/account-balances" : "/trial-balance") + query, ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading($"{trial.Period} · {(trial.IsBalanced ? "借贷平衡" : "借贷不平")}"));
                Rows.Children.Add(Text($"期初 借 {Money(trial.OpeningDebit)} / 贷 {Money(trial.OpeningCredit)} · 本期 借 {Money(trial.Debit)} / 贷 {Money(trial.Credit)} · 期末 借 {Money(trial.ClosingDebit)} / 贷 {Money(trial.ClosingCredit)}", "AccountingTrialTotals"));
                foreach (var row in trial.Items)
                    AddAccount(row.AccountId, $"{row.AccountCode} {row.Name}",
                        $"{row.AccountCode} {row.Name} · 期初 {Money(row.OpeningDebit)}/{Money(row.OpeningCredit)} · 本期 {Money(row.Debit)}/{Money(row.Credit)} · 期末 {Money(row.ClosingDebit)}/{Money(row.ClosingCredit)}");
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
        if (filter.Report == 1)
            _exportPeriod.Text = $"{filter.From:yyyy-MM-dd} 至 {filter.To:yyyy-MM-dd}";
        else
        {
            var period = await ReadPeriod(month, ct);
            ct.ThrowIfCancellationRequested();
            SetHelpPeriod(period?.Status);
            _exportPeriod.Text = period?.Status == 1 ? "期间已结账 · 可导出" : PeriodLabel(period);
        }
        _loadedFilter = filter;
        UpdateExport();
    }

    private ShopReportFilter SelectedFilter => _report.SelectedIndex == 1
        ? new(1, null, Number(_accountId), Clean(_auxiliary))
        {
            From = _from.Date is DateTime start ? DateOnly.FromDateTime(start) : null,
            To = _to.Date is DateTime end ? DateOnly.FromDateTime(end) : null
        }
        : new(_report.SelectedIndex, Clean(MonthInput));

    private void UpdateReportFields()
    {
        var ledger = _report.SelectedIndex == 1;
        _monthField.IsVisible = !ledger;
        _ledgerFields.IsVisible = ledger;
        _print.IsVisible = ledger;
        SetHelpSection(ledger ? "auxiliary" : null);
        UpdateExport();
    }

    private void ResetLedgerDates()
    {
        var today = DateTime.UtcNow;
        _from.Date = new DateTime(today.Year, today.Month, 1);
        _to.Date = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
    }

    private void SetLedgerAccount(long? id, string label)
    {
        _accountId = id;
        _accountButton.Text = label;
        UpdateExport();
    }

    private async Task ChooseLedgerAccountAsync(CancellationToken ct)
    {
        var accounts = await Get<ShopAccountingAccount[]>(Root + "/accounts", ct);
        ct.ThrowIfCancellationRequested();
        var account = await ShowAccountPickerAsync(accounts, accounts.FirstOrDefault(item => item.Id == _accountId), ct,
            forQuery: true, clear: () => SetLedgerAccount(null, "全部科目"), returnFocus: _accountButton);
        ct.ThrowIfCancellationRequested();
        if (account is not null)
            SetLedgerAccount(account.Id, $"{account.AccountCode} {account.Name}{(account.IsActive ? "" : " · 停用")}");
    }

    private void UpdateExport()
    {
        var ready = _loadedFilter is not null && _loadedFilter == SelectedFilter;
        var canDownload = ShopReportFilter.CanExport(Role, FeatureVersion) && ready && !_exporting;
        _export.IsEnabled = canDownload && _format.SelectedIndex >= 0;
        _print.IsEnabled = canDownload && _loadedFilter?.Report == 1;
        _export.Text = _exporting ? "正在生成…" : "导出";
        _exportStatus.Text = _report.SelectedIndex == 6 ? "销售渠道勾稽可在此查询。" : ready ? "" : "请先查询当前报表和筛选条件，再导出。";
    }

    private async Task ExportAsync(bool preview, CancellationToken ct)
    {
        if (!(preview ? _print.IsEnabled : _export.IsEnabled) || _loadedFilter is not { } filter)
            return;
        var format = preview ? ShopReportFormat.All.Single(item => item.Extension == "pdf") : ShopReportFormat.All[_format.SelectedIndex];
        _exporting = true;
        Filters.IsEnabled = false;
        UpdateExport();
        try
        {
            using var download = await DownloadReport(filter, format, ct);
            ct.ThrowIfCancellationRequested();
            if (preview)
            {
                try
                {
                    await OpenFinancePdfAsync(download.Content, "明细账预览", ct);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    Message("明细账 PDF 无法打开，请重试。");
                }
                return;
            }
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

    private void AddAccount(long id, string accountName, string description)
    {
        Rows.Children.Add(Action(description, "AccountingLedgerDrill", ct =>
        {
            SetLedgerAccount(id, accountName);
            _auxiliary.Text = "";
            _report.SelectedIndex = 1;
            _loadedFilter = null;
            return RefreshAsync(ct);
        }));
    }

    private void RenderStatement(ShopStatementRow[] rows, int page, int total)
    {
        foreach (var row in rows)
            AddAccount(row.AccountId, $"{row.AccountCode} {row.Name}", $"{row.AccountCode} {row.Name} · {Money(row.Amount)}");
        PageResult(page, total);
    }

    private async Task LoadLedger(int page, ShopReportFilter filter, CancellationToken ct)
    {
        if (filter.From is null || filter.To is null)
            throw new FormatException("请选择明细账的开始和结束日期。");
        var result = await Get<ShopLedgerPage>(Root + "/ledger" + Paging(page) + filter.LedgerDateFilters + filter.LedgerFilters, ct);
        ct.ThrowIfCancellationRequested();
        Rows.Children.Add(BusinessPageTypography.Title($"{result.From} 至 {result.To} · 明细账"));
        Rows.Children.Add(BusinessPageTypography.Section($"期初 {Money(result.Opening)} · 本期借 {Money(result.Debit)} · 本期贷 {Money(result.Credit)} · 期末 {Money(result.Closing)}"));
        if (result.Items.Length == 0)
            Rows.Children.Add(BusinessPageTypography.Body("没有符合条件的明细账记录。"));
        foreach (var line in result.Items)
        {
            var row = new VerticalStackLayout { Spacing = 4 };
            row.Children.Add(BusinessPageTypography.Body($"{line.VoucherDate} · {line.VoucherNumber} · {line.AccountCode} {line.AccountName}"));
            if (!string.IsNullOrWhiteSpace(line.Summary))
                row.Children.Add(BusinessPageTypography.Body(line.Summary));
            row.Children.Add(BusinessPageTypography.Body($"借 {Money(line.Debit)}　贷 {Money(line.Credit)}　余额 {Money(line.Balance)}"));
            row.Children.Add(Action("查看凭证", "AccountingVoucherDrill", async token =>
            {
                var voucher = await Get<ShopVoucherDetail>($"{Root}/vouchers/{line.VoucherKey}", token);
                token.ThrowIfCancellationRequested();
                RenderVoucher(voucher);
                await ShowDetailAsync(token);
            }));
            Rows.Children.Add(new Border { Padding = 8, Content = row });
        }
        PageResult(page, result.Total);
    }
}
