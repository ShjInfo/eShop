using System.Globalization;
using CommunityToolkit.Maui.Storage;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

public partial class PlatformExpensesView
{
    private string _ledgerView = "general";
    private string _centerKey = "";
    private string _accountCode = "";
    private string _statementRange = "month";
    private string _statementKey = "balance";
    private DateTime? _financeStart;
    private DateTime? _financeEnd;
    private string _cycleKind = "all";
    private string _cycleShop = "";
    private string _cycleCampaign = "";
    private bool _investorCycle;
    private readonly VerticalStackLayout _financeVoucher = new() { Spacing = 8 };

    private void ResetFinanceRange() => (_financeStart, _financeEnd) = (null, null);

    private void ResetFinanceReportFilters()
    {
        ResetFinanceRange();
        (_ledgerView, _centerKey, _accountCode) = ("general", "", "");
        (_statementRange, _statementKey) = ("month", "balance");
        (_cycleKind, _cycleShop, _cycleCampaign, _investorCycle) = ("all", "", "", false);
        _financeVoucher.Clear();
    }

    private static string FinanceQuery(params (string Key, string Value)[] fields) =>
        "?" + string.Join("&", fields.Where(field => !string.IsNullOrEmpty(field.Value))
            .Select(field => $"{field.Key}={Uri.EscapeDataString(field.Value)}"));

    private static string FinanceDate(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string FinanceAmount(decimal? amount) => amount is { } value ? Money(value) : "—";

    private Button FinanceAction(string title, Func<Task> action)
    {
        var button = Action(title);
        button.Clicked += async (_, _) =>
        {
            if (!_busy && _lifetime is not null && IsCurrent(_lifetime.Token)) await action();
        };
        return button;
    }

    private static Picker FinancePicker(string title, string[] labels, int selected)
    {
        var picker = new Picker { Title = title, FontSize = BusinessPageTypography.BodySize, ItemsSource = labels };
        picker.SelectedIndex = Math.Clamp(selected, 0, labels.Length - 1);
        return picker;
    }

    private static FlexLayout FinanceFields(params View[] fields)
    {
        var list = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        foreach (var field in fields)
        {
            field.Margin = new Thickness(0, 0, 8, 4);
            list.Add(field);
        }
        return list;
    }

    private void FinanceTable(VerticalStackLayout parent, string[] headers, IEnumerable<string[]> rows, int firstAmount)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 6, Padding = new Thickness(8, 6) };
        for (var i = 0; i < headers.Length; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(i < firstAmount ? 155 : 104)));
        Add(headers, true);
        var enumerator = rows.GetEnumerator();
        var more = Action("显示更多");
        void AddPage()
        {
            for (var i = 0; i < 50; i++)
            {
                if (!enumerator.MoveNext())
                {
                    enumerator.Dispose();
                    more.IsVisible = false;
                    return;
                }
                Add(enumerator.Current, false);
            }
        }
        more.Clicked += (_, _) =>
        {
            if (!_busy && _lifetime is not null && IsCurrent(_lifetime.Token)) AddPage();
        };
        AddPage();
        parent.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = grid });
        parent.Add(more);

        void Add(string[] values, bool header)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var col = 0; col < values.Length; col++)
            {
                var label = new Label
                {
                    Text = values[col], FontSize = BusinessPageTypography.TableSize,
                    FontAttributes = header ? FontAttributes.Bold : FontAttributes.None,
                    HorizontalTextAlignment = col >= firstAmount ? TextAlignment.End : TextAlignment.Start
                };
                grid.Add(label, col, row);
            }
        }
    }

    private async Task LoadFinanceReportAsync(string month, CancellationToken ct)
    {
        _financeVoucher.Clear();
        switch (_section)
        {
            case "ledger": await LoadNativeLedgerAsync(month, ct); break;
            case "statements": await LoadNativeStatementsAsync(month, ct); break;
            case "settlement-cycle": await LoadNativeCycleAsync(ct); break;
            case "investor-package": await LoadNativeInvestorAsync(month, ct); break;
        }
    }

    private async Task LoadNativeLedgerAsync(string month, CancellationToken ct)
    {
        var page = await _service.ReadFinanceLedgerAsync(FinanceQuery(("month", month), ("view", _ledgerView),
            ("center", _centerKey), ("account", _accountCode), ("page", _voucherPage.ToString(CultureInfo.InvariantCulture))), ct);
        if (!IsCurrent(ct)) return;
        string[] views = ["general", "trial", "sequence", "detail"];
        var view = FinancePicker("账表", ["总账", "试算平衡", "序时账", "明细账"], Array.IndexOf(views, _ledgerView));
        var centers = page.Centers.Prepend(new PlatformLedgerOption("", "平台合计")).ToArray();
        var center = FinancePicker("责任中心", centers.Select(item => item.Label).ToArray(),
            Array.FindIndex(centers, item => item.Key == _centerKey));
        var accounts = page.Accounts.Prepend(new PlatformLedgerOption("", "全部科目")).ToArray();
        var account = FinancePicker("科目", accounts.Select(item => item.Label).ToArray(),
            Array.FindIndex(accounts, item => item.Key == _accountCode));
        _results.Add(FinanceFields(view, center, account, FinanceAction("查询账表", async () =>
        {
            (_ledgerView, _centerKey, _accountCode) = (views[view.SelectedIndex], centers[center.SelectedIndex].Key, accounts[account.SelectedIndex].Key);
            _voucherPage = 1;
            await MoveAsync(0);
        })));
        AddVoucherLookup();

        if (_ledgerView is "general" or "detail")
            FinanceTable(_results, ["科目", "期初净额", "本期借方", "本期贷方", "期末净额"],
                page.Balances.Select(row => new[] { $"{row.Code} {row.Name}", Money(row.Opening), Money(row.Debit), Money(row.Credit), Money(row.Closing) }), 1);
        if (_ledgerView == "trial")
        {
            _results.Add(BusinessPageTypography.Body(page.DifferenceCount == 0 ? "各责任中心逐科目汇总与平台总账一致。" :
                $"{page.DifferenceCount} 个科目存在责任中心汇总差异。"));
            var totals = page.CenterTotals.Append(page.ConsolidatedCenters).Append(page.Platform);
            FinanceTable(_results, ["范围", "期初借方", "期初贷方", "本期借方", "本期贷方", "期末借方", "期末贷方"], totals.Select(row =>
                new[] { row.Name, Money(row.OpeningDebit), Money(row.OpeningCredit), Money(row.Debit), Money(row.Credit),
                    Money(row.ClosingDebit), Money(row.ClosingCredit) }), 1);
        }
        if (_ledgerView is "sequence" or "detail")
        {
            foreach (var item in page.Entries)
                _results.Add(FinanceFields(FinanceAction(item.Voucher, () => OpenNativeVoucherAsync(item.Voucher)),
                    BusinessPageTypography.Body($"{item.Date:yyyy-MM-dd} · {item.Center} · 借 {Money(item.Debit)} · 贷 {Money(item.Credit)}")));
            if (page.Entries.Length == 0) _results.Add(BusinessPageTypography.Body("所选范围内暂无凭证。"));
            if (_voucherPage > 1) _results.Add(FinanceAction("上一页凭证", async () => { _voucherPage--; await MoveAsync(0); }));
            if (page.HasMore) _results.Add(FinanceAction("下一页凭证", async () => { _voucherPage++; await MoveAsync(0); }));
        }
    }

    private void AddVoucherLookup()
    {
        var number = new Entry { Placeholder = "输入完整凭证号", MinimumWidthRequest = 190, FontSize = BusinessPageTypography.BodySize };
        _results.Add(FinanceFields(number, FinanceAction("查看原凭证", () => OpenNativeVoucherAsync(number.Text))));
        _results.Add(_financeVoucher);
    }

    private async Task OpenNativeVoucherAsync(string number)
    {
        if (string.IsNullOrWhiteSpace(number)) { _status.Text = "请输入完整凭证号。"; return; }
        _financeVoucher.Clear();
        await RunAsync(async ct =>
        {
            var voucher = await _service.ReadFinanceVoucherAsync(number.Trim(), ct);
            if (!IsCurrent(ct)) return;
            _financeVoucher.Add(BusinessPageTypography.Section($"原凭证 {voucher.Number}"));
            _financeVoucher.Add(BusinessPageTypography.Body($"{voucher.Date:yyyy-MM-dd} · {voucher.Center} · 所属账期 {voucher.SourceMonth}"));
            _financeVoucher.Add(BusinessPageTypography.Body($"{voucher.Description} {voucher.Reference}"));
            FinanceTable(_financeVoucher, ["科目", "辅助核算", "银行账户", "借方", "贷方"], voucher.Lines.Select(line =>
                new[] { $"{line.Code} {line.Name}", line.Auxiliary ?? "", line.Bank ?? "", Money(line.Debit), Money(line.Credit) }), 3);
            _financeVoucher.Add(BusinessPageTypography.Body($"合计  借 {Money(voucher.Lines.Sum(line => line.Debit))} · 贷 {Money(voucher.Lines.Sum(line => line.Credit))}"));
            for (Element item = _financeVoucher.Parent; item != null; item = item.Parent)
                if (item is ScrollView scroll) { await scroll.ScrollToAsync(_financeVoucher, ScrollToPosition.Start, true); break; }
        }, "正在读取财务凭证…");
    }

    private async Task LoadNativeStatementsAsync(string month, CancellationToken ct)
    {
        string[] ranges = ["month", "quarter", "year"];
        var range = FinancePicker("期间", ["月报", "季报", "年报"], Array.IndexOf(ranges, _statementRange));
        _results.Add(FinanceFields(range, FinanceAction("查询报表", async () =>
        {
            _statementRange = ranges[range.SelectedIndex];
            await MoveAsync(0);
        })));
        var query = FinanceQuery(("month", month), ("range", _statementRange));
        var report = await _service.ReadFinanceStatementsAsync(query, ct);
        if (!IsCurrent(ct)) return;
        if (report.Tables.Length == 0) return;
        var table = FinancePicker("报表", report.Tables.Select(item => item.Title).ToArray(),
            Array.FindIndex(report.Tables, item => item.Key == _statementKey));
        _results.Add(FinanceFields(table));
        var panel = new VerticalStackLayout { Spacing = 8 };
        _results.Add(panel);
        void Render()
        {
            panel.Clear();
            var selected = report.Tables[table.SelectedIndex];
            _statementKey = selected.Key;
            panel.Add(FinanceDownloads("statements", query + "&revision=" + Uri.EscapeDataString(report.Revision) +
                "&table=" + Uri.EscapeDataString(selected.Key), $"{selected.Key}-{month}"));
            if (selected.Key == "ledger")
            {
                foreach (var item in selected.Rows.Take(100))
                    panel.Add(FinanceFields(FinanceAction(item.Voucher, () => OpenNativeVoucherAsync(item.Voucher)),
                        BusinessPageTypography.Body($"{item.Date} · {item.Label} · {item.Center} · 借 {FinanceAmount(item.Amount)} · 贷 {FinanceAmount(item.Previous)}")));
                if (selected.Rows.Length > 100) panel.Add(BusinessPageTypography.Body("此处显示前 100 行，完整明细可下载。"));
            }
            else if (selected.Key == "ledger-balance")
                FinanceTable(panel, ["科目", "期初净额", "本期借方", "本期贷方", "期末净额"], selected.Rows.Select(StatementValues), 1);
            else
                FinanceTable(panel, ["项目", "本期", "上期", "上年同期", "本年累计"], selected.Rows.Select(StatementValues), 1);
        }
        table.SelectedIndexChanged += (_, _) => { if (IsCurrent(ct) && table.SelectedIndex >= 0) Render(); };
        Render();
        _results.Add(_financeVoucher);
        foreach (var note in report.Notes) _results.Add(BusinessPageTypography.Body(note));
    }

    private static string[] StatementValues(PlatformStatementRow row) =>
        [row.Label, FinanceAmount(row.Amount), FinanceAmount(row.Previous), FinanceAmount(row.PriorYear), FinanceAmount(row.YearToDate)];

    private View FinanceDownloads(string section, string query, string title) =>
        FinanceFields(Download("pdf", section, query, title), Download("xlsx", section, query, title));

    private Button Download(string format, string section, string query, string title) =>
        FinanceAction("下载 " + format.ToUpperInvariant(), () => RunAsync(async ct =>
        {
            var bytes = await _service.DownloadFinanceReportAsync(section, query + "&format=" + format, ct);
            if (!IsCurrent(ct)) return;
            using var stream = new MemoryStream(bytes, writable: false);
            var saved = await FileSaver.Default.SaveAsync($"platform-{title}.{format}", stream, ct);
            if (IsCurrent(ct)) _status.Text = saved.IsSuccessful ? "文件已保存。" : "文件未保存。";
        }, "正在下载报表…"));

    private (DatePicker Start, DatePicker End) FinanceDates()
    {
        var start = new DatePicker { MinimumDate = EarliestPayment, MaximumDate = Today(), Date = _financeStart ?? _month, Format = "yyyy-MM-dd" };
        var monthEnd = _month.AddMonths(1).AddDays(-1);
        var end = new DatePicker { MinimumDate = EarliestPayment, MaximumDate = Today(),
            Date = _financeEnd ?? (monthEnd < Today() ? monthEnd : Today()), Format = "yyyy-MM-dd" };
        return (start, end);
    }

    private bool ApplyFinanceDates(DatePicker start, DatePicker end)
    {
        var first = (DateTime?)start.Date;
        var last = (DateTime?)end.Date;
        if (!first.HasValue || !last.HasValue || first > last || (last - first).Value.TotalDays > 365)
        {
            _status.Text = "请选择有效日期，结算周期最长 366 天。";
            return false;
        }
        (_financeStart, _financeEnd) = (first, last);
        return true;
    }

    private async Task LoadNativeCycleAsync(CancellationToken ct)
    {
        var (start, end) = FinanceDates();
        string[] kinds = ["all", "fee", "held", "groupbuy"];
        var kind = FinancePicker("业务", ["全部业务", "商户平台收费", "商户代收待结算", "集采平台服务费"],
            Array.IndexOf(kinds, _cycleKind));
        var shop = new Entry { Placeholder = "店铺编号（选填）", Text = _cycleShop, Keyboard = Keyboard.Numeric };
        var campaign = new Entry { Placeholder = "集采活动编号（选填）", Text = _cycleCampaign, Keyboard = Keyboard.Numeric };
        _results.Add(FinanceFields(BusinessPageTypography.Body("开始日"), start, BusinessPageTypography.Body("截止日"), end, kind, shop, campaign,
            FinanceAction("查询结算周期", async () =>
            {
                if (!ApplyFinanceDates(start, end)) return;
                (_cycleKind, _cycleShop, _cycleCampaign) = (kinds[kind.SelectedIndex], shop.Text?.Trim() ?? "", campaign.Text?.Trim() ?? "");
                await MoveAsync(0);
            })));
        var query = FinanceQuery(("start", FinanceDate(((DateTime?)start.Date).Value)), ("end", FinanceDate(((DateTime?)end.Date).Value)),
            ("kind", _cycleKind), ("shopId", _cycleShop), ("campaign", _cycleCampaign));
        var report = await _service.ReadFinanceCycleAsync(query, ct);
        if (!IsCurrent(ct)) return;
        _results.Add(BusinessPageTypography.Body($"{report.Start:yyyy-MM-dd} 至 {report.End:yyyy-MM-dd} · 人民币"));
        AddVoucherLookup();
        _results.Add(BusinessPageTypography.Section("周期结算汇总"));
        _results.Add(DownloadTable("balances"));
        if (report.Balances.Length == 0) _results.Add(BusinessPageTypography.Body("所选周期无结算余额或变动。"));
        FinanceTable(_results, ["业务", "店铺", "来源", "期初未结", "应结", "调整", "实际收付", "期末未结", "总账余额", "差异"],
            report.Balances.Select(row => new[] { FinanceKind(row.Kind), row.Shop, row.Scope, Money(row.Opening), Money(row.Due),
                Money(row.Adjustment), Money(row.Paid), Money(row.Closing), Money(row.Ledger), Money(row.Difference) }), 3);
        _results.Add(BusinessPageTypography.Section("周期凭证明细"));
        _results.Add(DownloadTable("lines"));
        FinanceTable(_results, ["业务", "店铺", "业务日", "过账日", "凭证", "原单或流水", "事项", "应结", "调整", "实际收付"],
            report.Lines.Select(row => new[] { FinanceKind(row.Kind), row.Shop, $"{row.Date:yyyy-MM-dd}", $"{row.PostingDate:yyyy-MM-dd}",
                row.Voucher, row.Reference, row.Action, Money(row.Due), Money(row.Adjustment), Money(row.Paid) }), 7);
        if (_cycleKind is "all" or "groupbuy")
        {
            _results.Add(BusinessPageTypography.Section("集采货款结算来源"));
            _results.Add(DownloadTable("goods"));
            FinanceTable(_results, ["活动", "店铺", "结算日期", "订单货款", "扣减", "已付", "待付", "平台服务费"],
                report.Goods.Select(row => new[] { row.Campaign.ToString(CultureInfo.InvariantCulture), row.Shop, $"{row.Settled:yyyy-MM-dd}",
                    Money(row.Gross), Money(row.Loss), Money(row.Paid), Money(row.Outstanding), Money(row.Fee) }), 3);
            _results.Add(BusinessPageTypography.Section("货款付款索引"));
            _results.Add(DownloadTable("goods-payments"));
            FinanceTable(_results, ["活动", "店铺编号", "付款流水", "已付"], report.GoodsPayments.Select(row =>
                new[] { row.Campaign.ToString(CultureInfo.InvariantCulture), row.ShopId.ToString(CultureInfo.InvariantCulture), row.Reference, Money(row.Amount) }), 3);
        }

        View DownloadTable(string table) => FinanceDownloads("settlement-cycle", query + "&version=" +
            Uri.EscapeDataString(report.Version) + "&table=" + table, $"settlement-{table}-{report.Start:yyyy-MM-dd}-{report.End:yyyy-MM-dd}");
    }

    private static string FinanceKind(string kind) => kind switch
    {
        "held" => "商户代收待结算",
        "groupbuy" => "集采平台服务费",
        _ => "商户平台收费"
    };

    private async Task LoadNativeInvestorAsync(string month, CancellationToken ct)
    {
        var (start, end) = FinanceDates();
        _results.Add(FinanceFields(FinanceAction("查询月度资料包", async () => { _investorCycle = false; await MoveAsync(0); })));
        _results.Add(FinanceFields(BusinessPageTypography.Body("开始日"), start, BusinessPageTypography.Body("截止日"), end,
            FinanceAction("查询结算周期资料包", async () =>
            {
                if (!ApplyFinanceDates(start, end)) return;
                _investorCycle = true;
                await MoveAsync(0);
            })));
        var scope = _investorCycle && _financeStart is { } first && _financeEnd is { } last
            ? $"{FinanceDate(first)}_{FinanceDate(last)}" : "month";
        if (scope != "month")
            month = _financeEnd.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var query = FinanceQuery(("month", month), ("scope", scope));
        var archives = await _service.ReadFinanceInvestorReleasesAsync(query, ct);
        if (!IsCurrent(ct)) return;
        var panel = new VerticalStackLayout { Spacing = 8 };
        _results.Add(panel);
        if (archives.Length != 0)
        {
            _results.Add(BusinessPageTypography.Section("已批准版本"));
            foreach (var item in archives)
            {
                _results.Add(BusinessPageTypography.Body($"{item.ReleasedAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm} · {item.Version[..12]}"));
                _results.Add(FinanceDownloads("investor-package", query + "&version=" + Uri.EscapeDataString(item.Version) + "&released=true",
                    $"investor-approved-{month}-{item.Version[..12]}"));
            }
        }
        var report = await _service.ReadFinanceInvestorAsync(query, ct);
        if (!IsCurrent(ct)) return;
        panel.Add(BusinessPageTypography.Section($"{report.Month} · 内部预览 · {report.Version[..12]}"));
        panel.Add(FinanceDownloads("investor-package", query + "&version=" + Uri.EscapeDataString(report.Version),
            $"investor-preview-{month}-{report.Version[..12]}"));
        if (Shell.Current is AppShell { IsPlatformAdmin: true })
            panel.Add(NativeDisclosureEditor(report, query, ct));
        if (Shell.Current is AppShell { IsPlatformAdmin: true } && report.Disclosure is { Audit: not "pending" } &&
            !archives.Any(item => item.Version == report.Version))
            panel.Add(FinanceAction("批准归档", async () =>
            {
                if (!await DisplayAlertAsync("批准归档",
                    "确认已经核对金额、重大事项和审计状态，并核实相关材料？", "确认批准", "取消") || !IsCurrent(ct)) return;
                await RunAsync(async token =>
                {
                    await _service.ApproveNativeInvestorAsync(query, new(report.Version, true), token);
                    if (!IsCurrent(token)) return;
                    _results.Clear();
                    await LoadNativeInvestorAsync(month, token);
                    if (IsCurrent(token)) _status.Text = "资料包已批准归档。";
                }, "正在批准归档…");
            }));
        foreach (var note in report.Notes) panel.Add(BusinessPageTypography.Body(note));
        foreach (var group in report.Rows.GroupBy(row => row.Section))
        {
            panel.Add(BusinessPageTypography.Section(group.Key));
            FinanceTable(panel, ["项目", "本期", "上期", "上年同期", "本年累计"], group.Select(row =>
                new[] { row.Label, FinanceAmount(row.Current), FinanceAmount(row.Previous), FinanceAmount(row.PriorYear), FinanceAmount(row.YearToDate) }), 1);
        }
    }
}
