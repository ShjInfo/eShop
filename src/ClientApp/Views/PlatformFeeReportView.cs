using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

internal sealed class PlatformFeeReportView : VerticalStackLayout
{
    private static readonly string[] ReceivableHeaders =
        ["小区", "开店数量", "注册客户", "计费营收", "交易服务费（1%）", "工具费", "预计收费", "已出账应收", "待核对\n销售／工具费"];
    private static readonly string[] ShopReceivableHeaders = ["店铺", "计费营收", "交易服务费（1%）", "工具费", "预计收费", "已出账应收"];
    private readonly ShopRegistrationService _service;
    private readonly CancellationToken _scope;
    private readonly Func<bool> _isCurrent;
    private readonly VerticalStackLayout _summary = new() { Spacing = 8 };
    private readonly Button _previous = new() { Text = "上月", FontSize = 14 };
    private readonly Button _next = new() { Text = "下月", FontSize = 14 };
    private readonly Button _refresh = new() { Text = "刷新", FontSize = 14 };
    private readonly Label _periodLabel = BusinessPageTypography.Section("");
    private DateOnly _period = CurrentMonth();

    internal PlatformFeeReportView(ShopRegistrationService service, CancellationToken scope, Func<bool> isCurrent)
    {
        _service = service;
        _scope = scope;
        _isCurrent = isCurrent;
        Spacing = 8;
        Add(BusinessPageTypography.Title("平台收费月报"));
        var controls = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        foreach (var control in new View[] { _periodLabel, _previous, _next, _refresh })
        {
            control.Margin = new Thickness(0, 0, 8, 4);
            controls.Add(control);
        }
        Add(controls);
        Add(_summary);
        _previous.Clicked += async (_, _) => await LoadAsync(_period.AddMonths(-1));
        _next.Clicked += async (_, _) => await LoadAsync(_period.AddMonths(1));
        _refresh.Clicked += async (_, _) => await LoadAsync(_period);
    }

    private static DateOnly CurrentMonth()
    {
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        return new(now.Year, now.Month, 1);
    }

    internal Task LoadAsync() => LoadAsync(_period);

    private async Task LoadAsync(DateOnly period)
    {
        _period = period;
        var month = period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        _periodLabel.Text = month;
        _previous.IsEnabled = _next.IsEnabled = _refresh.IsEnabled = false;
        _summary.Clear();
        _summary.Add(BusinessPageTypography.Body("正在读取收费月报…"));
        try
        {
            var data = await _service.ReadPlatformFeeReportAsync(month, _scope);
            if (_scope.IsCancellationRequested || !_isCurrent()) return;
            _summary.Clear();
            _summary.Add(Caption("金额单位为元。开店和注册客户数为截至所选月末的累计数。预计收费汇总数据齐全的待出账店铺。"));
            if (data.Total.MissingSales + data.Total.MissingToolStatus > 0)
                _summary.Add(Caption($"销售待核对 {data.Total.MissingSales} 家，工具费待确认 {data.Total.MissingToolStatus} 家。相关金额列仅汇总已取得的数据。"));
            if (data.Total.ChangedBillingBases > 0)
                _summary.Add(Caption($"有 {data.Total.ChangedBillingBases} 家店的销售净额在出账后发生变化，请查看逐店明细核对。"));
            _summary.Add(Section(data, receipts: false));
            _summary.Add(Section(data, receipts: true));
        }
        catch (OperationCanceledException) when (_scope.IsCancellationRequested) { }
        catch (Exception error) when (error is ShopOperationsRequestException or HttpRequestException or OperationCanceledException
            or System.Text.Json.JsonException or InvalidOperationException)
        {
            if (_scope.IsCancellationRequested || !_isCurrent()) return;
            _summary.Clear();
            _summary.Add(BusinessPageTypography.Body("收费月报暂不可用，请刷新重试。"));
        }
        finally
        {
            if (!_scope.IsCancellationRequested && _isCurrent())
            {
                _previous.IsEnabled = period > new DateOnly(2000, 1, 1);
                _next.IsEnabled = period < CurrentMonth();
                _refresh.IsEnabled = true;
            }
        }
    }

    internal static View Section(PlatformFeeReport data, bool receipts)
    {
        var heading = receipts ? "实收" : "应收";
        var section = new VerticalStackLayout { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        section.Add(BusinessPageTypography.Section(heading));
        if (receipts) section.Add(Caption("按所选账单月份统计截至查询时的到账。"));
        var table = Table(receipts ? ["小区", "实收", "未收"] : ReceivableHeaders);
        var details = new VerticalStackLayout { Spacing = 8 };
        Guid? selected = null;
        foreach (var row in data.Districts)
        {
            var button = new Button { Text = row.Name, FontSize = BusinessPageTypography.TableSize, MinimumHeightRequest = 44,
                BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#247047"), Padding = new Thickness(8, 4) };
            SemanticProperties.SetDescription(button, $"查看{row.Name}逐店{heading}明细");
            button.Clicked += (_, _) =>
            {
                details.Clear();
                selected = selected == row.DistrictId ? null : row.DistrictId;
                if (selected.HasValue) ShowShops(details, row, heading, receipts);
            };
            AddSummaryRow(table, row, button, receipts);
        }
        AddSummaryRow(table, data.Total, Cell(data.Total.Name, false, true), receipts, total: true);
        section.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = table });
        section.Add(details);
        return section;
    }

    internal static void ShowShops(VerticalStackLayout detail, PlatformFeeSummary district, string heading, bool receipts)
    {
        detail.Add(BusinessPageTypography.Section($"{district.Name} · 逐店{heading}明细"));
        if (district.Shops.Length == 0)
        {
            detail.Add(Caption("该小区当月没有已开通店铺。"));
            return;
        }
        var table = Table(receipts ? ["店铺", "实收", "未收"] : ShopReceivableHeaders);
        foreach (var shop in district.Shops)
            AddRow(table, receipts
                ? [Cell(shop.Name, false), Cell(Money(shop.Received)), Cell(Money(shop.Outstanding))]
                : [Cell(shop.BillingBasisChanged ? $"{shop.Name}\n出账后营收变化" : shop.Name, false),
                    Cell(Money(shop.NetSales, "待核对")), Cell(Money(shop.TransactionFee)),
                    Cell(Money(shop.ToolFee, "待确认")), Cell(Money(shop.Estimated)), Cell(Money(shop.Receivable))]);
        detail.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = table });
        detail.Add(Caption(receipts ? "到账凭据可在网页维护工作台登记。" : "工具费资格和出账凭据可在网页维护工作台登记。"));
    }

    private static void AddSummaryRow(Grid grid, PlatformFeeSummary row, View name, bool receipts, bool total = false)
    {
        string[] values = receipts ? [Money(row.Received), Money(row.Outstanding)]
            : [row.OpenedShops.ToString(), row.RegisteredCustomers?.ToString() ?? "仅管理员可见", Money(row.NetSales),
                Money(row.TransactionFee), Money(row.ToolFee), Money(row.Estimated), Money(row.Receivable),
                $"{row.MissingSales} / {row.MissingToolStatus}"];
        AddRow(grid, [name, ..values.Select(value => Cell(value, true, total))], total);
    }

    private static Grid Table(string[] headers)
    {
        var table = new Grid { ColumnSpacing = 1, RowSpacing = 1 };
        for (var i = 0; i < headers.Length; i++)
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 0 ? 150 : 105) });
        AddRow(table, headers.Select((label, i) => Cell(label, i != 0, true)).ToArray(), true);
        return table;
    }

    private static void AddRow(Grid table, View[] cells, bool highlighted = false)
    {
        var row = table.RowDefinitions.Count;
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < cells.Length; i++)
        {
            if (highlighted) cells[i].BackgroundColor = Application.Current?.RequestedTheme == AppTheme.Dark
                ? Color.FromArgb("#273b34") : Color.FromArgb("#eff6f2");
            table.Add(cells[i], i, row);
        }
    }

    private static Label Cell(string text, bool number = true, bool bold = false) => new()
    {
        Text = text, FontSize = bold ? BusinessPageTypography.SectionSize : BusinessPageTypography.TableSize,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None, Padding = new Thickness(7),
        HorizontalTextAlignment = number ? TextAlignment.End : TextAlignment.Start,
        VerticalTextAlignment = TextAlignment.Center, FontAutoScalingEnabled = true
    };

    private static Label Caption(string text) => new() { Text = text, FontSize = BusinessPageTypography.CaptionSize };
    private static string Money(decimal? amount, string missing = "—") => amount?.ToString("N2", CultureInfo.InvariantCulture) ?? missing;
}
