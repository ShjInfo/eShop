using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public sealed class TradeReminderPage(ShopRegistrationService service, CustomerContext customers) : ContentPageBase
{
    private readonly Label _status = BusinessPageTypography.Body("");
    private readonly VerticalStackLayout _items = new() { Spacing = 12 };
    private readonly Button _toggle = ActionButton("开启系统通知");
    private readonly HashSet<(int, Guid, string)> _seen = [];
    private CancellationTokenSource? _request;
    private IDispatcherTimer? _timer;
    private CustomerContext.Scope? _account;
    private bool _loaded;
    private bool _busy;
    private bool _notify;
    protected override bool RefreshCurrencyOnAppearing => false;

    protected override async void OnAppearing()
    {
        if (Content is null)
        {
            Title = "交易提醒";
            _toggle.Clicked += async (_, _) => await ToggleAsync();
            _status.IsVisible = false;
            _status.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(Label.Text))
                    _status.IsVisible = !string.IsNullOrWhiteSpace(_status.Text);
            };
            var refresh = ActionButton("刷新");
            refresh.Clicked += async (_, _) => await RefreshAsync();
            Content = new ScrollView
            {
                Content = new VerticalStackLayout
                {
                    Padding = 16, Spacing = 12,
                    Children = { new HorizontalStackLayout { Spacing = 10, Children = { refresh, _toggle } }, _status, _items }
                }
            };
            TaskPageNavigation.Attach(this);
        }

        base.OnAppearing();
        _request = new();
        _account = customers.Current.Scope;
        _busy = false;
        _loaded = false;
        _toggle.IsEnabled = false;
        customers.Changed += AccountChanged;
        await RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        customers.Changed -= AccountChanged;
        Reset();
        base.OnDisappearing();
    }

    private void Reset()
    {
        _timer?.Stop();
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
        _items.Clear();
        _seen.Clear();
        _notify = false;
        _toggle.Text = "开启系统通知";
        _toggle.IsEnabled = false;
    }

    private void AccountChanged() => Dispatcher.Dispatch(() =>
    {
        if (_account is null || customers.IsCurrent(_account)) return;
        Reset();
        _status.Text = "账号或后端已切换，请重新打开交易提醒。";
    });

    private async Task ToggleAsync()
    {
        if (_notify)
        {
            _notify = false;
            _timer?.Stop();
            _toggle.Text = "开启系统通知";
            _status.Text = "系统通知已关闭，仍可刷新查看站内提醒。";
            return;
        }
        if (_request is null || _account?.IsAuthenticated != true) return;
        var current = _request;
        var allowed = await TradeReminderDeviceNotice.TryEnableAsync();
        if (_request != current || !customers.IsCurrent(_account)) return;
        if (!allowed)
        {
            _status.Text = "当前设备未授权或无法显示系统通知，仍可查看站内提醒。";
            return;
        }
        _notify = true;
        _toggle.Text = "关闭系统通知";
        _status.Text = "本页保持打开时检查新提醒，关闭应用后请重新打开查看。";
        if (_timer is null)
        {
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(30);
            _timer.Tick += async (_, _) => await RefreshAsync();
        }
        _timer.Start();
    }

    private async Task RefreshAsync()
    {
        if (_account?.IsAuthenticated != true)
        {
            _status.Text = "请先登录平台账号，再打开交易提醒。";
            return;
        }

        if (_request is not { } request || _busy || !customers.IsCurrent(_account)) return;
        var ct = request.Token;
        _busy = true;
        try
        {
            var feed = await service.GetTradeRemindersAsync(ct);
            if (ct.IsCancellationRequested || !customers.IsCurrent(_account)) return;
            var hasNew = false;
            _items.Clear();
            _toggle.IsEnabled = feed.Available;
            foreach (var item in feed.Items)
            {
                hasNew |= _seen.Add((item.ShopId, item.EventKey, item.Kind));
                var order = ActionButton($"查看订单 {item.OrderNumber}");
                order.Clicked += async (_, _) => await OpenOrderAsync(item);
                var detail = new VerticalStackLayout { Padding = 12, Spacing = 6 };
                detail.Add(BusinessPageTypography.Section(item.Title));
                detail.Add(BusinessPageTypography.Body(item.Detail));
                detail.Add(BusinessPageTypography.Body($"{item.OccurredOnUtc.ToLocalTime():yyyy-MM-dd HH:mm}"));
                if (item.StartsAtUtc is { } starts && item.EndsAtUtc is { } ends)
                    detail.Add(BusinessPageTypography.Body($"改期时段：{starts.ToLocalTime():MM-dd HH:mm}－{ends.ToLocalTime():MM-dd HH:mm}"));
                detail.Add(order);
                _items.Add(new Border { Content = detail, Stroke = new SolidColorBrush(Color.FromArgb("#A0ADA9")), StrokeThickness = 1 });
            }
            var deviceNoticeFailed = _loaded && _notify && hasNew && !TradeReminderDeviceNotice.Show();
            _loaded = true;
            _status.Text = !feed.Available ? "当前账号暂无可查看的试点交易提醒。"
                : feed.Partial ? "部分店铺提醒暂不可用，请稍后刷新。"
                : feed.Items.Length == 0 ? "暂无交易提醒。"
                : _notify ? "已开启本页的系统通知。" : "";
            if (deviceNoticeFailed)
                _status.Text = "当前设备无法显示系统通知，新提醒仍可在本页查看。";
            if (!feed.Available && _notify) await ToggleAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested && customers.IsCurrent(_account))
                _status.Text = "交易提醒暂时无法加载，请稍后刷新。";
        }
        finally { if (_request == request) _busy = false; }
    }

    internal static Button ActionButton(string text)
    {
        var button = new Button { Text = text, FontSize = 14, MinimumHeightRequest = 44, HorizontalOptions = LayoutOptions.Start };
        button.SetAppThemeColor(Button.BackgroundColorProperty, Color.FromArgb("#E9F1EF"), Color.FromArgb("#26332C"));
        button.SetAppThemeColor(Button.TextColorProperty, Color.FromArgb("#245B50"), Colors.White);
        return button;
    }

    private async Task OpenOrderAsync(TradeReminder item)
    {
        if (_request is not { } request || _account is null || !customers.IsCurrent(_account)) return;
        var ct = request.Token;
        try
        {
            var order = await service.GetTradeReminderOrderAsync(item.ShopId, item.RequestId, ct);
            if (ct.IsCancellationRequested || !customers.IsCurrent(_account)) return;
            var scope = _account;
            await Navigation.PushAsync(new TradeReminderOrderPage(order, item.ShopId, customers, scope));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested && customers.IsCurrent(_account))
                _status.Text = "无法查看此订单，请核对账号后重试。";
        }
    }
}

internal sealed class TradeReminderOrderPage : ContentPageBase
{
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    protected override bool RefreshCurrencyOnAppearing => false;

    internal TradeReminderOrderPage(StoreOrder order, int shop, CustomerContext customers, CustomerContext.Scope scope)
    {
        _customers = customers;
        _scope = scope;
        Title = "订单详情";
        var body = new VerticalStackLayout { Padding = 16, Spacing = 12 };
        body.Add(BusinessPageTypography.Section(order.OrderNumber));
        body.Add(BusinessPageTypography.Body(order.StatusText));
        if (order.HasPickupCode) body.Add(BusinessPageTypography.Body($"本单提货码：{order.PickupCode}"));
        foreach (var line in order.Items)
            body.Add(BusinessPageTypography.Body($"{line.ProductName} × {line.Quantity}"));
        var more = TradeReminderPage.ActionButton("打开本店订单");
        more.Clicked += async (_, _) =>
        {
            if (_customers.IsCurrent(_scope))
                await Shell.Current.GoToAsync($"StoreCheckout?shopId={shop}&lockShop=true&section=orders");
        };
        if (order.CanRepeatPurchase)
        {
            var repeat = TradeReminderPage.ActionButton("按上次清单选购");
            repeat.Clicked += async (_, _) =>
            {
                if (_customers.IsCurrent(_scope))
                    await Shell.Current.GoToAsync($"RepeatPurchase?shopId={shop}&orderId={order.RequestId:D}");
            };
            body.Add(repeat);
        }
        body.Add(more);
        Content = new ScrollView { Content = body };
        TaskPageNavigation.Attach(this);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _customers.Changed += CheckAccount;
        CheckAccount();
    }

    protected override void OnDisappearing()
    {
        _customers.Changed -= CheckAccount;
        base.OnDisappearing();
    }

    private void CheckAccount()
    {
        if (_customers.IsCurrent(_scope)) return;
        Dispatcher.Dispatch(() => Content = BusinessPageTypography.Body("账号或后端已切换，请返回交易提醒。"));
    }
}