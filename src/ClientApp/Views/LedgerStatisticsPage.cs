using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.PersonalLedger;

namespace eShop.ClientApp.Views;

public sealed partial class LedgerStatisticsPage : ContentPage
{
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly LedgerStore _store;
    private readonly string _owner;
    private readonly DatePicker _from = new() { FontSize = 14, Format = "yyyy-MM-dd" };
    private readonly DatePicker _to = new() { FontSize = 14, Format = "yyyy-MM-dd" };
    private readonly Picker _period = new() { Title = "汇总方式", ItemsSource = new[] { "按天", "按星期", "按月" }, SelectedIndex = 2, FontSize = 14 };
    private readonly Label _notice = BusinessPageTypography.Body("");
    private readonly VerticalStackLayout _rows = new() { Spacing = 12 };
    private readonly VerticalStackLayout _filters = new() { Spacing = 8 };
    private LedgerReport _report;
    private int _version;
    private bool _exporting;
    private readonly Action _privacyCheck;

    public LedgerStatisticsPage(CustomerContext customers, LedgerStore store, DateTime from, DateTime to, Action privacyCheck = null)
    {
        _customers = customers; _scope = customers.Current.Scope; _store = store; _owner = LedgerSyncService.Owner(_scope);
        _privacyCheck = privacyCheck;
        Title = "统计与导出"; _from.Date = from; _to.Date = to;
        BusinessPageTypography.ApplyPageTitle(this);
        var excel = new Button { Text = "导出 Excel", FontSize = 14, MinimumHeightRequest = 44 };
        var pdf = new Button { Text = "导出 PDF", FontSize = 14, MinimumHeightRequest = 44 };
        excel.Clicked += async (_, _) => await ExportAsync(false);
        pdf.Clicked += async (_, _) => await ExportAsync(true);
        var dates = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) } };
        dates.Add(new VerticalStackLayout { Spacing = 4, Children = { BusinessPageTypography.Body("开始日期"), _from } });
        dates.Add(new VerticalStackLayout { Spacing = 4, Children = { BusinessPageTypography.Body("结束日期"), _to } }, 1);
        _filters.Add(dates);
        foreach (var button in new[] { excel, pdf }) { button.BackgroundColor = Color.FromArgb("#EDF4F1"); button.TextColor = Color.FromArgb("#245B50"); }
        _filters.Add(new HorizontalStackLayout { Spacing = 8, Children = { excel, pdf } });
        BuildCharts();
        _rows.IsVisible = false;
        var detail = new Button { Text = "展开统计明细 ▾", FontSize = 14, MinimumHeightRequest = 44, BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50") };
        detail.Clicked += (_, _) => { _rows.IsVisible = !_rows.IsVisible; detail.Text = _rows.IsVisible ? "收起统计明细 ▴" : "展开统计明细 ▾"; };
        var body = new VerticalStackLayout { Padding = 16, Spacing = 14, HorizontalOptions = LayoutOptions.Center, Children =
        {
            _filters,
            new Label { Text = "星期按周一至周日汇总；不同币种分别计算。退款按实际到账日抵减原分类支出，净支出可为负数。导出不含凭据图片。", FontSize = 12, TextColor = Colors.Gray },
            _notice, _chartSection, detail, _rows
        } };
        SizeChanged += (_, _) => { if (Width > 0) body.WidthRequest = Math.Min(940, Width); };
        Content = new ScrollView { Content = body };
        _from.DateSelected += async (_, _) => await RefreshAsync();
        _to.DateSelected += async (_, _) => await RefreshAsync();
        _period.SelectedIndexChanged += async (_, _) => await RefreshAsync();
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing(); _customers.Changed += ScopeChanged; await RefreshAsync();
    }
    protected override void OnDisappearing() { _customers.Changed -= ScopeChanged; _version++; base.OnDisappearing(); }
    private void ScopeChanged()
    {
        if (_customers.IsCurrent(_scope)) return;
        Dispatcher.Dispatch(() => { _version++; _report = null; _rows.Clear(); ClearChart(); _filters.IsEnabled = false; _notice.Text = "账号或环境已切换，请重新打开统计。"; });
    }
    private void Check() { _privacyCheck?.Invoke(); if (!_scope.IsAuthenticated || !_customers.IsCurrent(_scope)) throw new InvalidOperationException("账号或环境已切换，请重新打开统计。"); }
    internal async Task RefreshAsync()
    {
        int version = ++_version;
        try
        {
            Check();
            var snapshot = await _store.SnapshotAsync(_owner); Check();
            if (version != _version) return;
            var groups = snapshot.Records.GroupBy(x => x.Id).ToArray();
            int conflicts = groups.Count(x => x.Select(y => y.Entry).Distinct().Count() > 1);
            var entries = groups.Where(x => x.Select(y => y.Entry).Distinct().Count() == 1 && x.First().Entry is not null).Select(x => x.First().Entry);
            _report = LedgerStatistics.Create(entries, _from.Date ?? DateTime.Today, _to.Date ?? DateTime.Today, (LedgerPeriod)Math.Max(0, _period.SelectedIndex));
            RefreshCharts();
            _notice.Text = $"共 {_report.Entries.Length} 笔" + (conflicts > 0 ? $"；{conflicts} 笔同步冲突未计入，请返回处理后再导出。" : "");
            _rows.Clear();
            AddRows("收支合计", _report.Totals);
            AddRows("按时间统计", _report.ByTime);
            AddRows("按分类统计", _report.ByCategory);
        }
        catch (Exception error) { _report = null; _rows.Clear(); ClearChart(); _notice.Text = error is InvalidOperationException or FormatException ? error.Message : "统计暂时无法读取，请重新打开重试。"; }
    }
    private void AddRows(string title, LedgerStatistic[] rows)
    {
        _rows.Add(BusinessPageTypography.Section(title));
        int shown = 0;
        var content = new VerticalStackLayout { Spacing = 8 };
        var more = new Button { Text = "显示更多", FontSize = 14, MinimumHeightRequest = 44 };
        void Next()
        {
            foreach (var row in rows.Skip(shown).Take(60))
                content.Add(new Border { Padding = 10, Stroke = Color.FromArgb("#DCE8E3"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 }, Content = new VerticalStackLayout { Spacing = 4, Children =
                {
                    BusinessPageTypography.Body($"{row.Label} · {row.Currency} · {row.Count} 笔"),
                    BusinessPageTypography.Body($"收入 {row.Income:0.00}　净支出 {row.Expense:0.00}　差额 {row.Net:0.00}"),
                    new Label { Text = $"已抵减退款 {row.Refund:0.00} · 不计收支 {row.Neutral:0.00}", FontSize = 12, TextColor = Colors.Gray }
                } } });
            shown += 60; more.IsVisible = shown < rows.Length;
        }
        more.Clicked += (_, _) => Next(); Next(); _rows.Add(content); _rows.Add(more);
        if (rows.Length == 0) content.Add(BusinessPageTypography.Body("所选日期内没有流水。"));
    }
    private async Task ExportAsync(bool pdf)
    {
        if (_exporting) return;
        _exporting = true; _filters.IsEnabled = false;
        try
        {
            Check();
            await RefreshAsync(); Check();
            var report = _report ?? throw new InvalidOperationException("请先选择有效日期范围。");
            if ((await _store.ConflictsAsync(_owner)).Length > 0) throw new InvalidOperationException("请先返回小账本处理同步冲突，再导出完整统计。");
            var name = $"小账本-{report.From:yyyyMMdd}-{report.To:yyyyMMdd}.{(pdf ? "pdf" : "xlsx")}";
            var path = Path.Combine(FileSystem.CacheDirectory, Guid.NewGuid().ToString("N") + "-" + name);
            await Task.Run(() => { using var stream = File.Create(path); if (pdf) LedgerReportExporter.Pdf(stream, report); else LedgerReportExporter.Excel(stream, report); });
            Check();
            await using var input = File.OpenRead(path);
            var saved = await FileSaver.Default.SaveAsync(name, input, CancellationToken.None);
            Check(); _notice.Text = saved.IsSuccessful ? $"已导出 {name}" : "导出未保存，可重新选择保存位置。";
        }
        catch (Exception error) { _notice.Text = error is InvalidOperationException or FormatException ? error.Message : "导出失败，请检查存储空间和保存位置后重试。"; }
        finally { _exporting = false; if (_customers.IsCurrent(_scope)) _filters.IsEnabled = true; }
    }
}
