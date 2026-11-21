using System.Globalization;
using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views.Governance;

public partial class LedgerView : ContentPage, IQueryAttributable
{
    internal int? ShopId { get; private set; }
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("shopId", out var id) && int.TryParse(id?.ToString(), out var shop)) ShopId = shop;
    }
    private readonly IGovernanceService _service;
    private string? _loadedMonth;
    private bool _groupBuying;
    private bool _busy;

    public LedgerView(IGovernanceService service)
    {
        _service = service;
        InitializeComponent();
        MonthPicker.Date = DateTime.UtcNow.AddHours(8).Date;
        MonthPicker.DateSelected += (_, _) => ClearResult();
    }

    protected override void OnAppearing()
    {
        if (Content is not AdminNavigationHost)
            AdminNavigationHost.WrapChild(this, "shop-platform-ledger", navigateCurrent: true);
        base.OnAppearing();
    }

    private void ClearResult()
    {
        _loadedMonth = null;
        Summary.Text = Status.Text = "";
        PdfButton.IsEnabled = CsvButton.IsEnabled = false;
    }

    private void OnClusterChanged(object? sender, TextChangedEventArgs e) => ClearResult();

    private void OnTab(object? sender, EventArgs e)
    {
        if (_busy) return;
        _groupBuying = ReferenceEquals(sender, GroupBuyingTab);
        PlatformTab.IsEnabled = _groupBuying;
        GroupBuyingTab.IsEnabled = !_groupBuying;
        ClusterPanel.IsVisible = _groupBuying;
        ExportPanel.IsVisible = !_groupBuying;
        ClearResult();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        QueryButton.IsEnabled = MonthPicker.IsEnabled = ClusterId.IsEnabled = !busy;
        PlatformTab.IsEnabled = !busy && _groupBuying;
        GroupBuyingTab.IsEnabled = !busy && !_groupBuying;
    }

    private async void OnQuery(object? sender, EventArgs e)
    {
        var selected = MonthPicker.Date;
        if (!selected.HasValue) return;
        ClearResult();
        SetBusy(true);
        try
        {
            var month = selected.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            if (_groupBuying)
            {
                if (!long.TryParse(ClusterId.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var clusterId) || clusterId <= 0)
                {
                    Status.Text = "请输入有效的簇编号。";
                    return;
                }
                var buying = await _service.GetGroupBuyingLedgerAsync(clusterId, month, CancellationToken.None);
                Summary.Text = $"{month} · 簇 {clusterId}\n采购额 {buying.Procurement:N2} 元\n节省额 {buying.Savings:N2} 元\n平台服务费 {buying.PlatformFee:N2} 元";
                return;
            }
            var row = await _service.GetLedgerAsync(month, CancellationToken.None);
            var coverage = row.CoverageRate?.ToString("0.##%") ?? "不适用";
            Summary.Text = $"{row.Month}\n收入 {row.Revenue:N2} 元\n成本 {row.Cost:N2} 元\n净收益 {row.NetIncome:N2} 元\n覆盖率 {coverage}（{row.CoveredShops}/{row.EligibleShops}）\n服务费率 {row.ServiceFeeRate:0.##%}，上限 {row.FeeCap:0.##%}";
            Summary.Text += $"\n数据来源：{row.SourceReference}\n发布时间（北京时间）：{row.PublishedAt?.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}";
            _loadedMonth = row.Month;
            PdfButton.IsEnabled = CsvButton.IsEnabled = true;
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally { SetBusy(false); }
    }

    private async void OnExport(object? sender, EventArgs e)
    {
        if (_loadedMonth is not { } month) return;
        var format = ReferenceEquals(sender, PdfButton) ? "pdf" : "csv";
        PdfButton.IsEnabled = CsvButton.IsEnabled = false;
        SetBusy(true);
        try
        {
            using var stream = new MemoryStream(await _service.ExportLedgerAsync(month, format, CancellationToken.None));
            var result = await FileSaver.Default.SaveAsync($"platform-ledger-{month}.{format}", stream, CancellationToken.None);
            Status.Text = result.IsSuccessful ? "已保存。" : "文件未保存。";
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            SetBusy(false);
            PdfButton.IsEnabled = CsvButton.IsEnabled = true;
        }
    }
}
