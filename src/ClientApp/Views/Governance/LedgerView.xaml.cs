using System.Globalization;
using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views.Governance;

public partial class LedgerView : ContentPage
{
    private readonly IGovernanceService _service;
    private string? _loadedMonth;

    public LedgerView(IGovernanceService service)
    {
        _service = service;
        InitializeComponent();
        MonthPicker.Date = DateTime.UtcNow.AddHours(8).Date;
        MonthPicker.DateSelected += (_, _) => ClearResult();
    }

    private void ClearResult()
    {
        _loadedMonth = null;
        Summary.Text = Status.Text = "";
        PdfButton.IsEnabled = CsvButton.IsEnabled = false;
    }

    private async void OnQuery(object? sender, EventArgs e)
    {
        var selected = MonthPicker.Date;
        if (!selected.HasValue) return;
        ClearResult();
        QueryButton.IsEnabled = MonthPicker.IsEnabled = false;
        try
        {
            var month = selected.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var row = await _service.GetLedgerAsync(month, CancellationToken.None);
            var coverage = row.CoverageRate?.ToString("0.##%") ?? "不适用";
            Summary.Text = $"{row.Month}\n收入 {row.Revenue:N2} 元\n成本 {row.Cost:N2} 元\n净收益 {row.NetIncome:N2} 元\n覆盖率 {coverage}（{row.CoveredShops}/{row.EligibleShops}）\n服务费率 {row.ServiceFeeRate:0.##%}，上限 {row.FeeCap:0.##%}";
            Summary.Text += $"\n数据来源：{row.SourceReference}\n发布时间（北京时间）：{row.PublishedAt?.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}";
            _loadedMonth = row.Month;
            PdfButton.IsEnabled = CsvButton.IsEnabled = true;
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally { QueryButton.IsEnabled = MonthPicker.IsEnabled = true; }
    }

    private async void OnExport(object? sender, EventArgs e)
    {
        if (_loadedMonth is not { } month) return;
        var format = ReferenceEquals(sender, PdfButton) ? "pdf" : "csv";
        PdfButton.IsEnabled = CsvButton.IsEnabled = QueryButton.IsEnabled = MonthPicker.IsEnabled = false;
        try
        {
            using var stream = new MemoryStream(await _service.ExportLedgerAsync(month, format, CancellationToken.None));
            var result = await FileSaver.Default.SaveAsync($"platform-ledger-{month}.{format}", stream, CancellationToken.None);
            Status.Text = result.IsSuccessful ? "已保存。" : "文件未保存。";
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally { PdfButton.IsEnabled = CsvButton.IsEnabled = QueryButton.IsEnabled = MonthPicker.IsEnabled = true; }
    }
}
