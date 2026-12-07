using System.Globalization;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.PersonalLedger;
using eShop.ConsumptionCalendar;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

internal sealed class ProfileConsumptionCalendarView : Border
{
    private static readonly string[] Weekdays = ["一", "二", "三", "四", "五", "六", "日"];
    private readonly VerticalStackLayout _content = new() { Spacing = 8 };
    private readonly VerticalStackLayout _calendar = new() { Spacing = 8 };
    private CalendarEntry[] _entries = [];
    private DateOnly _month;
    private DateOnly _selected;
    private readonly string _title;
    private readonly Func<DateOnly, Task> _loadMonth;

    public ProfileConsumptionCalendarView() : this("消费日历", null) { }

    internal ProfileConsumptionCalendarView(string title, Func<DateOnly, Task> loadMonth)
    {
        _title = title;
        _loadMonth = loadMonth;
        Content = _content;
        Padding = 10;
        StrokeThickness = 1;
        StrokeShape = new RoundRectangle { CornerRadius = 8 };
        this.SetAppTheme<Brush>(StrokeProperty, new SolidColorBrush(Color.FromArgb("#DCE8E0")),
            new SolidColorBrush(Color.FromArgb("#40544A")));
        AutomationId = "ProfileConsumptionCalendar";
        Clear();
    }

    public void Clear()
    {
        _entries = [];
        _calendar.Children.Clear();
        _content.Children.Clear();
        IsVisible = false;
    }

    public void ShowMessage(string text, Func<Task> open = null)
    {
        Clear();
        if (!string.IsNullOrEmpty(_title)) _content.Add(BusinessPageTypography.Section(_title));
        _content.Add(BusinessPageTypography.Body(text));
        if (open is not null)
        {
            var unlock = new Button { Text = "解锁查看日历", FontSize = 14, MinimumHeightRequest = 44, HorizontalOptions = LayoutOptions.Start };
            unlock.Clicked += async (_, _) =>
            {
                unlock.IsEnabled = false;
                try { await open(); }
                finally { unlock.IsEnabled = true; }
            };
            _content.Add(unlock);
        }
        IsVisible = true;
    }

    public void Show(CalendarEntry[] entries, DateOnly? month = null, bool incomplete = false)
    {
        var today = DateOnly.FromDateTime(month.HasValue ? DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime : DateTime.Now);
        _month = month ?? new(today.Year, today.Month, 1);
        _selected = today.Year == _month.Year && today.Month == _month.Month ? today : _month;
        _entries = entries;
        _content.Children.Clear();
        if (!string.IsNullOrEmpty(_title)) _content.Add(BusinessPageTypography.Section(_title));
        if (incomplete) _content.Add(BusinessPageTypography.Body("部分流水暂无法核实或读取，合计仅包含已核实的记录。"));
        _content.Add(_calendar);
        Render();
        IsVisible = true;
    }

    private void Render()
    {
        _calendar.Children.Clear();
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 6 };
        header.Add(MonthButton("上月", -1), 0);
        var label = BusinessPageTypography.Section(_month.ToString("yyyy 年 M 月", CultureInfo.InvariantCulture));
        label.HorizontalTextAlignment = TextAlignment.Center;
        label.VerticalTextAlignment = TextAlignment.Center;
        header.Add(label, 1);
        header.Add(MonthButton("下月", 1), 2);
        _calendar.Add(header);

        var monthRows = _entries.Where(entry => entry.Date.Year == _month.Year && entry.Date.Month == _month.Month).ToArray();
        foreach (var group in monthRows.GroupBy(entry => entry.Currency).OrderBy(group => group.Key))
        {
            var spent = group.Where(entry => !entry.Refund).Sum(entry => entry.Amount);
            var refund = group.Where(entry => entry.Refund).Sum(entry => entry.Amount);
            var totals = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 5 };
            totals.Add(Total("支出", Money(group.Key, spent)), 0);
            totals.Add(Total("退款", Money(group.Key, refund)), 1);
            totals.Add(Total("净支出", Money(group.Key, spent - refund)), 2);
            _calendar.Add(totals);
        }
        if (monthRows.Length == 0) _calendar.Add(BusinessPageTypography.Body("本月暂无支出或退款。"));

        var rowsByDay = monthRows.ToLookup(entry => entry.Date);
        var dayCount = DateTime.DaysInMonth(_month.Year, _month.Month);
        var start = ((int)_month.DayOfWeek + 6) % 7;
        var grid = new Grid { RowSpacing = 3, ColumnSpacing = 3 };
        for (var i = 0; i < 7; i++)
        {
            grid.ColumnDefinitions.Add(new(GridLength.Star));
            grid.Add(new Label { Text = Weekdays[i], FontSize = 13, HorizontalTextAlignment = TextAlignment.Center }, i, 0);
        }
        for (var i = 0; i <= (start + dayCount - 1) / 7 + 1; i++) grid.RowDefinitions.Add(new(GridLength.Auto));
        for (var i = 0; i < dayCount; i++)
        {
            var date = _month.AddDays(i);
            var entries = rowsByDay[date].ToArray();
            grid.Add(DayCell(date, entries), (start + i) % 7, (start + i) / 7 + 1);
        }
        _calendar.Add(grid);

        _calendar.Add(BusinessPageTypography.Section($"{_selected:M 月 d 日}明细"));
        if (!rowsByDay[_selected].Any()) _calendar.Add(BusinessPageTypography.Body("当天暂无支出或退款。"));
        foreach (var entry in rowsByDay[_selected])
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 6 };
            row.Add(BusinessPageTypography.Body($"{entry.Category} · {(entry.Refund ? "退款" : "支出")}"), 0);
            var amount = BusinessPageTypography.Body(Money(entry.Currency, entry.Amount));
            amount.HorizontalTextAlignment = TextAlignment.End;
            row.Add(amount, 1);
            _calendar.Add(row);
        }
    }

    private Button MonthButton(string title, int offset)
    {
        var button = CalendarAction(title);
        var first = _loadMonth is null ? 1 : 2;
        var last = _loadMonth is null ? 9999 : 9998;
        button.IsEnabled = offset < 0 ? _month > new DateOnly(first, 1, 1) : _month < new DateOnly(last, 12, 1);
        button.Clicked += async (_, _) =>
        {
            var month = _month.AddMonths(offset);
            if (_loadMonth is not null)
            {
                await _loadMonth(month);
                return;
            }
            _month = month;
            _selected = _month;
            Render();
        };
        return button;
    }

    internal static Button CalendarAction(string title)
    {
        var button = new Button { Text = title, FontSize = 14, MinimumHeightRequest = 44, Padding = new Thickness(10, 0),
            BorderWidth = 1, CornerRadius = 6 };
        button.SetAppThemeColor(Button.BackgroundColorProperty, Color.FromArgb("#F3F8F4"), Color.FromArgb("#26332C"));
        button.SetAppThemeColor(Button.BorderColorProperty, Color.FromArgb("#749484"), Color.FromArgb("#667D6F"));
        button.SetAppThemeColor(Button.TextColorProperty, Color.FromArgb("#244936"), Color.FromArgb("#DCE9E2"));
        return button;
    }

    private View DayCell(DateOnly date, CalendarEntry[] entries)
    {
        var selected = date == _selected;
        var button = new Button { Padding = 0, MinimumWidthRequest = 0, MinimumHeightRequest = 44, CornerRadius = 5,
            BorderWidth = 1, AutomationId = $"LedgerCalendarDay_{date:yyyyMMdd}" };
        button.SetAppThemeColor(Button.BackgroundColorProperty, Color.FromArgb(selected ? "#E2F0E7" : "#F7FAF8"),
            Color.FromArgb(selected ? "#314D3D" : "#26332C"));
        button.SetAppThemeColor(Button.BorderColorProperty, Color.FromArgb(selected ? "#4A795E" : "#DCE8E0"), Color.FromArgb("#667D6F"));
        SemanticProperties.SetDescription(button, $"{date:M月d日}，{entries.Length}笔{(selected ? "，已选" : "")}");
        button.Clicked += (_, _) => { _selected = date; Render(); };
        var content = new VerticalStackLayout { InputTransparent = true, VerticalOptions = LayoutOptions.Center, Spacing = 1 };
        content.Add(new Label { Text = date.Day.ToString(CultureInfo.InvariantCulture), FontSize = 14, HorizontalTextAlignment = TextAlignment.Center });
        if (entries.Length > 0)
        {
            var singleCurrency = entries.All(entry => entry.Currency == entries[0].Currency);
            var net = entries.Sum(entry => entry.Refund ? -entry.Amount : entry.Amount);
            var compact = singleCurrency && entries[0].Currency == "CNY" && Math.Abs(net) < 1000 ? Money("CNY", net) : $"{entries.Length} 笔";
            content.Add(new Label { Text = compact, FontSize = 10, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation });
        }
        AutomationProperties.SetIsInAccessibleTree(content, false);
        return new Grid { Children = { button, content } };
    }

    private static VerticalStackLayout Total(string caption, string amount) => new()
    {
        Spacing = 2,
        Children = { new Label { Text = caption, FontSize = 12 }, new Label { Text = amount, FontSize = 14, FontAttributes = FontAttributes.Bold } }
    };

    private string Money(string currency, decimal amount)
    {
        var format = _loadMonth is null ? "0.00" : "0.00##";
        return currency == "CNY"
            ? (amount < 0 ? "-¥" : "¥") + Math.Abs(amount).ToString(format, CultureInfo.InvariantCulture)
            : currency + " " + amount.ToString(format, CultureInfo.InvariantCulture);
    }
}

internal sealed class PlatformConsumptionPage : ContentPage
{
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly eShop.ClientApp.Services.Shops.ShopRegistrationService _service;
    private readonly ProfileConsumptionCalendarView _calendar;
    private CancellationTokenSource _request;
    private bool _visible;

    internal PlatformConsumptionPage(CustomerContext customers, CustomerContext.Scope scope,
        eShop.ClientApp.Services.Shops.ShopRegistrationService service)
    {
        _customers = customers;
        _scope = scope;
        _service = service;
        _calendar = new(null, LoadAsync);
        Title = "平台消费";
        var close = ProfileConsumptionCalendarView.CalendarAction("返回概览");
        close.HorizontalOptions = LayoutOptions.Start;
        close.Clicked += async (_, _) => await Navigation.PopAsync();
        var scopeNote = BusinessPageTypography.Body("当前仅显示试点店铺的消费；平台级日历尚未成立。");
        Content = new ScrollView { Padding = 12, Content = new VerticalStackLayout { Spacing = 8, Children = { close, scopeNote, _calendar } } };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _customers.Changed += AccountChanged;
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        await LoadAsync(new(now.Year, now.Month, 1));
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        _customers.Changed -= AccountChanged;
        _request?.Cancel();
        _calendar.Clear();
        base.OnDisappearing();
    }

    private void AccountChanged() => Dispatcher.Dispatch(() =>
    {
        if (!_visible || _customers.IsCurrent(_scope)) return;
        _request?.Cancel();
        _calendar.ShowMessage("账号已切换，请返回「我的」重新打开。");
    });

    private async Task LoadAsync(DateOnly month)
    {
        if (!_visible || !_customers.IsCurrent(_scope))
        {
            _calendar.ShowMessage("账号已切换，请返回「我的」重新打开。");
            return;
        }
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        _calendar.ShowMessage("正在读取平台消费…");
        bool IsCurrent() => _visible && !request.IsCancellationRequested && _customers.IsCurrent(_scope);
        try
        {
            var data = await _service.GetPlatformConsumptionAsync(month, request.Token);
            if (!IsCurrent()) return;
            if (!data.Available)
            {
                _calendar.ShowMessage("平台消费暂未开放。");
                return;
            }
            _calendar.Show(data.Entries.Select(entry => new CalendarEntry(entry.Date, entry.Refund, entry.Currency,
                entry.Amount, $"{entry.Shop} · {entry.OrderNumber}")).ToArray(), month, data.Incomplete);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent()) _calendar.ShowMessage("暂时无法读取平台消费，请稍后重试。");
            System.Diagnostics.Debug.WriteLine($"[Profile] Platform consumption unavailable: {error.GetType().Name}");
        }
        finally { if (_request == request) _request = null; }
    }
}

internal sealed class ProtectedConsumptionCalendarPage : ContentPage
{
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly LedgerPrivacy _privacy;
    private readonly LedgerStore _store;
    private readonly ProfileConsumptionCalendarView _calendar = new();
    private bool _visible;

    public ProtectedConsumptionCalendarPage(CustomerContext customers, CustomerContext.Scope scope, LedgerPrivacy privacy, LedgerStore store)
    {
        _customers = customers;
        _scope = scope;
        _privacy = privacy;
        _store = store;
        Title = "消费日历";
        Content = new ScrollView { Content = _calendar, Padding = 12 };
        LedgerPrivacyGate.Register(privacy);
        LedgerPrivacyGate.Attach(this, privacy);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _privacy.Changed += Refresh;
        _customers.Changed += Refresh;
        Refresh();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        _privacy.Changed -= Refresh;
        _customers.Changed -= Refresh;
        _privacy.Lock();
        _calendar.Clear();
        base.OnDisappearing();
    }

    private void Refresh() => Dispatcher.Dispatch(async () =>
    {
        _calendar.Clear();
        if (!_visible || _privacy.IsLocked) return;
        if (!_customers.IsCurrent(_scope))
        {
            _privacy.Lock();
            return;
        }
        try
        {
            var entries = await ReadAsync(_store, _scope);
            if (_visible && !_privacy.IsLocked && _customers.IsCurrent(_scope)) _calendar.Show(entries);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or OverflowException or System.Text.Json.JsonException)
        {
            if (_visible && !_privacy.IsLocked && _customers.IsCurrent(_scope))
                _calendar.ShowMessage("暂时无法读取消费记录，请到小账本核对后重试。");
        }
    });

    internal static async Task<CalendarEntry[]> ReadAsync(LedgerStore store, CustomerContext.Scope scope)
    {
        var entries = await store.ReadAsync(LedgerSyncService.Owner(scope));
        LedgerRefunds.Validate(entries);
        return LedgerCalendarProjection.Create(entries);
    }
}
