using eShop.ClientApp.Services.PersonalLedger;

namespace eShop.ClientApp.Views;

public sealed partial class LedgerStatisticsPage
{
    private readonly VerticalStackLayout _chartSection = new() { Spacing = 8, IsVisible = false };
    private readonly LedgerChartView _chart = new() { AutomationId = "LedgerChart" };
    private readonly Picker _chartKind = new() { ItemsSource = new[] { "柱状图", "折线图", "饼图" }, SelectedIndex = 0, FontSize = 14, AutomationId = "LedgerChartKind" };
    private readonly Picker _chartScope = new() { ItemsSource = new[] { "按时间", "按分类" }, SelectedIndex = 0, FontSize = 14 };
    private readonly Picker _chartCurrency = new() { Title = "币种", FontSize = 14 };
    private readonly Picker _chartMetric = new() { ItemsSource = new[] { "收支对比", "净支出", "收入" }, SelectedIndex = 0, FontSize = 14 };
    private readonly VerticalStackLayout _legend = new() { Spacing = 4 };
    private readonly Label _chartSelection = BusinessPageTypography.Body("点按图形查看精确数值");
    private readonly Label _chartHint = new() { FontSize = 12, TextColor = Colors.Gray };
    private readonly Label _chartPageLabel = new() { FontSize = 12, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.Center };
    private Button _chartPrevious, _chartNext;
    private int _chartPage;
    private bool _updatingChart;

    private void BuildCharts()
    {
        var top = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) } };
        top.Add(_chartKind); top.Add(_chartScope, 1); top.Add(_chartCurrency, 2);
        var options = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) } };
        options.Add(_chartMetric); options.Add(_period, 1);
        _chartPrevious = ChartButton("上一段", () => { _chartPage--; UpdateChart(); });
        _chartNext = ChartButton("下一段", () => { _chartPage++; UpdateChart(); });
        var paging = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        paging.Add(_chartPrevious); paging.Add(_chartPageLabel, 1); paging.Add(_chartNext, 2);
        foreach (var picker in new[] { _chartKind, _chartScope, _chartCurrency, _chartMetric })
            picker.SelectedIndexChanged += (_, _) =>
            {
                if (_updatingChart) return;
                _updatingChart = true;
                bool pie = _chartKind.SelectedIndex == 2;
                if (pie) { _chartScope.SelectedIndex = 1; if (_chartMetric.SelectedIndex == 0) _chartMetric.SelectedIndex = 1; }
                _chartScope.IsEnabled = !pie; _chartPage = 0; _updatingChart = false; UpdateChart();
            };
        _chart.Selected += point => _chartSelection.Text = _chartMetric.SelectedIndex switch
        {
            1 => $"{point.Label} · 净支出 {point.Expense:0.00} {_chartCurrency.SelectedItem}",
            2 => $"{point.Label} · 收入 {point.Income:0.00} {_chartCurrency.SelectedItem}",
            _ => $"{point.Label} · 收入 {point.Income:0.00} · 净支出 {point.Expense:0.00} {_chartCurrency.SelectedItem}"
        };
        _chartSection.Add(BusinessPageTypography.Section("收支图表")); _chartSection.Add(top); _chartSection.Add(options);
        _chartSection.Add(_legend); _chartSection.Add(_chart); _chartSection.Add(_chartSelection); _chartSection.Add(paging); _chartSection.Add(_chartHint);
    }
    private static Button ChartButton(string text, Action action)
    {
        var button = new Button { Text = text, FontSize = 12, MinimumHeightRequest = 40, Padding = new Thickness(10, 6), BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50") };
        button.Clicked += (_, _) => action(); return button;
    }
    private void ClearChart() { _chartSection.IsVisible = false; _chart.Show(null); _legend.Clear(); _chartSelection.Text = ""; }
    private void RefreshCharts()
    {
        var selected = _chartCurrency.SelectedItem?.ToString();
        var currencies = _report.Totals.Select(x => x.Currency).ToArray();
        _updatingChart = true; _chartCurrency.ItemsSource = currencies;
        _chartCurrency.SelectedIndex = currencies.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(currencies, selected)); _updatingChart = false; _chartPage = 0; UpdateChart();
    }
    private void UpdateChart()
    {
        if (_report is null || _chartCurrency.SelectedItem is not string currency) { ClearChart(); return; }
        _chartSection.IsVisible = true;
        bool pie = _chartKind.SelectedIndex == 2;
        var data = pie ? LedgerChartData.Pie(_report, currency, _chartMetric.SelectedIndex == 2) : LedgerChartData.Create(_report, currency, _chartScope.SelectedIndex == 1, _chartPage);
        _chartPage = data.PageIndex; _chart.Show(data, _chartKind.SelectedIndex, _chartMetric.SelectedIndex);
        _chart.HeightRequest = data.Points.Length == 0 ? 110 : 260;
        _chartSelection.Text = data.Points.Length == 0 ? data.Message : "点按图形查看精确数值";
        _chartPrevious.IsVisible = _chartNext.IsVisible = !pie && data.PageCount > 1;
        _chartPrevious.IsEnabled = _chartPage > 0; _chartNext.IsEnabled = _chartPage + 1 < data.PageCount;
        _chartPageLabel.Text = pie ? $"{currency} · 共 {data.TotalCount} 个有效分类" : $"{currency} · 第 {_chartPage + 1} / {data.PageCount} 段 · 共 {data.TotalCount} 项";
        _legend.Clear();
        if (pie)
        {
            decimal total = data.Points.Sum(x => _chartMetric.SelectedIndex == 2 ? x.Income : x.Expense);
            for (int i = 0; i < data.Points.Length; i++)
            {
                var point = data.Points[i]; decimal value = _chartMetric.SelectedIndex == 2 ? point.Income : point.Expense;
                var label = new Label { Text = $"■ {point.Label} · {value:0.00} · {(total == 0 ? 0 : value / total):P1}", FontSize = 12, TextColor = LedgerChartView.PieColors[i % LedgerChartView.PieColors.Length] }; _legend.Add(label);
            }
            _chartHint.Text = data.Message.Length > 0 ? data.Message : "分类较多时，小分类合并为其余分类；占比以本币种完整分类金额为分母。不计收支不纳入图表。";
        }
        else
        {
            if (_chartMetric.SelectedIndex != 1) _legend.Add(new Label { Text = "■ 收入", FontSize = 12, TextColor = LedgerChartView.IncomeColor });
            if (_chartMetric.SelectedIndex != 2) _legend.Add(new Label { Text = "■ 净支出（已抵减退款，可为负数）", FontSize = 12, TextColor = LedgerChartView.ExpenseColor });
            _chartHint.Text = "按当前币种分别显示；时间范围中无流水的期间按 0 显示。不计收支不纳入图表。";
        }
    }
}
