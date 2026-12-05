using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public sealed class RepeatPurchasePage : ContentPageBase, IQueryAttributable
{
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly IShopContext _shops;
    private readonly Label _message = BusinessPageTypography.Body("");
    private readonly VerticalStackLayout _items = new() { Spacing = 12 };
    private readonly Button _add = TradeReminderPage.ActionButton("确认将可购项加入本店购物车");
    private CancellationTokenSource? _request;
    private CustomerContext.Scope? _account;
    private int? _browseShop;
    private int _shop;
    private Guid _order;
    private RepeatPurchasePreview? _review;
    private bool _busy;
    protected override bool RefreshCurrencyOnAppearing => false;

    public RepeatPurchasePage(ShopRegistrationService service, CustomerContext customers, IShopContext shops)
    {
        _service = service;
        _customers = customers;
        _shops = shops;
        Title = "按上次清单选购";
        var reload = TradeReminderPage.ActionButton("重新核对清单");
        reload.Clicked += async (_, _) => await RunAsync(LoadAsync);
        _add.IsVisible = false;
        _add.Clicked += async (_, _) => await RunAsync(AddAsync);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children = { _message, reload, _items, _add } }
        };
        TaskPageNavigation.Attach(this);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        query.TryGetValue("shopId", out var shop);
        query.TryGetValue("orderId", out var order);
        int.TryParse(shop?.ToString(), out _shop);
        Guid.TryParse(order?.ToString(), out _order);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _request = new();
        _account = _customers.Current.Scope;
        _browseShop = _shops.CurrentShopId;
        _busy = false;
        _customers.Changed += ScopeChanged;
        _shops.ShopChanged += ShopChanged;
        await RunAsync(LoadAsync);
    }

    protected override void OnDisappearing()
    {
        _customers.Changed -= ScopeChanged;
        _shops.ShopChanged -= ShopChanged;
        Reset();
        base.OnDisappearing();
    }

    private void ShopChanged(object? sender, EventArgs args) => ScopeChanged();
    private bool IsCurrent() => _account is { IsAuthenticated: true } account &&
        _customers.IsCurrent(account) && _shops.CurrentShopId == _browseShop;

    private void ScopeChanged() => Dispatcher.Dispatch(() =>
    {
        if (_request is null || IsCurrent()) return;
        Reset();
        _message.Text = "账号或店铺已切换，请从当前订单重新打开清单。";
    });

    private void Reset()
    {
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
        _review = null;
        _items.Clear();
        _add.IsVisible = false;
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_request is not { } request || _busy || !IsCurrent()) return;
        var ct = request.Token;
        _busy = true;
        _add.IsEnabled = false;
        _message.Text = "";
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!ct.IsCancellationRequested && IsCurrent())
                _message.Text = error is ShopOperationsRequestException
                    ? error.Message : "暂时无法核对选购清单，请刷新后重试。";
        }
        finally
        {
            if (_request == request)
            {
                _busy = false;
                _add.IsEnabled = _review?.CanAdd == true;
            }
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        _review = null;
        _add.IsVisible = false;
        _items.Clear();
        if (_shop <= 0 || _order == Guid.Empty)
        {
            _message.Text = "请从本人历史订单进入。";
            return;
        }

        var preview = await _service.ReadRepeatPurchaseAsync(_shop, _order, ct);
        if (!IsCurrent() || ct.IsCancellationRequested) return;
        _review = preview;
        _items.Add(BusinessPageTypography.Section(preview.ShopName));
        _items.Add(BusinessPageTypography.Body(preview.BusinessStatus));
        _items.Add(BusinessPageTypography.Body(preview.BusinessHours));
        _items.Add(BusinessPageTypography.Body($"当前交付方式 {preview.Delivery}"));
        foreach (var line in preview.Lines)
        {
            var detail = new VerticalStackLayout { Padding = 12, Spacing = 5 };
            detail.Add(BusinessPageTypography.Section($"{line.Name} × {line.Quantity}"));
            detail.Add(BusinessPageTypography.Body($"原规格 {line.PreviousSpecification} · {Money(line.PreviousPrice, preview.PreviousCurrency)}"));
            if (!string.IsNullOrWhiteSpace(line.CurrentSpecification))
                detail.Add(BusinessPageTypography.Body($"当前规格 {line.CurrentSpecification}"));
            if (line.CurrentPrice is { } price)
            {
                var change = price != line.PreviousPrice || preview.Currency != preview.PreviousCurrency ? " · 价格已变" : "";
                detail.Add(BusinessPageTypography.Body($"当前单价 {Money(price, preview.Currency)}{change}"));
            }
            if (line.AvailableStock is { } stock) detail.Add(BusinessPageTypography.Body($"当前库存 {stock} 件"));
            if (line.CurrentDeliveryDate is { } delivery)
            {
                var change = delivery != line.PreviousDeliveryDate ? " · 交付日已变" : "";
                detail.Add(BusinessPageTypography.Body($"当前交付日 {delivery:yyyy-MM-dd}{change}"));
            }
            if (line.CurrentName is { } name) detail.Add(BusinessPageTypography.Body($"当前名称 {name}"));
            detail.Add(BusinessPageTypography.Body(line.Problem ??
                (line.CartQuantityAfter is { } total ? $"加入后本店购物车共 {total} 件同规格商品" : "可加入本店购物车")));
            _items.Add(new Border { Content = detail, Stroke = new SolidColorBrush(Color.FromArgb("#A0ADA9")), StrokeThickness = 1 });
        }
        if (preview.CartSubtotalAfter is { } subtotal)
            _items.Add(BusinessPageTypography.Body($"加入后本店购物车商品小计 {Money(subtotal, preview.Currency)}"));
        _add.IsVisible = preview.CanAdd;
    }

    private static string Money(decimal amount, string currency) =>
        Services.Theme.CurrencyDisplayState.Current.Format(amount, currency);

    private async Task AddAsync(CancellationToken ct)
    {
        if (_review?.Confirmation is not { } confirmation) return;
        _review = null;
        _add.IsVisible = false;
        if (!await _service.AddRepeatPurchaseAsync(_shop, _order, new(confirmation), ct))
        {
            _message.Text = "尚未确认加购结果，请先核对本店购物车。";
            return;
        }
        if (IsCurrent() && !ct.IsCancellationRequested)
            await Shell.Current.GoToAsync($"StoreCheckout?shopId={_shop}&lockShop=true");
    }
}