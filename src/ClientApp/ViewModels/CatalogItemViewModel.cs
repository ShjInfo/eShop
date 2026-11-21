using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class CatalogItemViewModel : ViewModelBase
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private Func<Task> _addAction;
    private CatalogItem _observedItem;
    private bool _observing = true;
    private readonly CustomerContext _customers;
    private CustomerContext.Scope _headerCustomerScope;
    private CatalogDetailHeader _header;
    private Func<Task> _shopCartAction;
    private Func<int> _readShopCartCount;
    private Func<bool> _canEditShopCart;
    private bool _watchingCustomer;
    private Func<Task> _dismissAction;
    private Func<Task> _exitShopAction;
    private Func<bool> _canExitShop;
    public bool CanExitShop => !IsPreview && IsShopProduct && _exitShopAction is not null && _canExitShop?.Invoke() == true;
    [ObservableProperty] private bool _isPreview;
    public bool IsShopProduct => CatalogItem?.ShopId > 0;
    public int? DetailShopId => IsShopProduct ? CatalogItem.ShopId : null;
    public string HeaderName => _header?.Name ?? (IsShopProduct ? $"店铺 {CatalogItem.ShopId}" : "街商汇");
    public ImageSource HeaderLogo => _header?.Logo;
    public Color HeaderAccent => _header?.Accent ?? Color.FromArgb("#155E63");
    public bool UseHeaderInitial => HeaderLogo is null;
    public string HeaderInitial => string.IsNullOrEmpty(HeaderName) ? "店" : System.Globalization.StringInfo.GetNextTextElement(HeaderName);
    public bool CanEditShopCart => IsShopProduct && _header?.ShopId == CatalogItem.ShopId &&
        _shopCartAction is not null && _canEditShopCart?.Invoke() == true;
    private bool IsHeaderSessionCurrent => !IsPreview && IsShopProduct && _customers is not null &&
        _headerCustomerScope is not null && _customers.IsCurrent(_headerCustomerScope) && _customers.CurrentShop?.Id == DetailShopId;
    public string DetailCustomerName => IsHeaderSessionCurrent ? _customers.Current.Name : "";
    public bool CanOpenPrivateMessages => IsHeaderSessionCurrent && _headerCustomerScope.IsAuthenticated;
    public int DetailUnreadCount => CanOpenPrivateMessages ? _customers.Current.UnreadCount : 0;
    public bool HasDetailUnreadMessages => DetailUnreadCount > 0;
    public string DetailUnreadBadgeText => DetailUnreadCount > 99 ? "99+" : DetailUnreadCount.ToString();
    public bool HasShopCartItems => ShopCartCount > 0;
    public string ShopCartBadgeText => ShopCartCount > 99 ? "99+" : ShopCartCount.ToString();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShopCartItems)), NotifyPropertyChangedFor(nameof(ShopCartBadgeText))]
    private int _shopCartCount;
    public IReadOnlyList<CatalogPromotionDetail> PromotionDetails => CatalogItem?.GetPromotionDetails(
        amount => Services.Theme.CurrencyDisplayState.Current.Format(amount)) ?? [];
    [ObservableProperty] private string _message = "";

    [ObservableProperty] private CatalogItem _catalogItem;

    public CatalogItemViewModel(IAppEnvironmentService appEnvironmentService, INavigationService navigationService,
        CustomerContext customers = null) :
        base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _customers = customers;
    }

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        base.ApplyQueryAttributes(query);

        CatalogItem = query.ValueAs<CatalogItem>("CatalogItem");
        _headerCustomerScope = _customers?.Current.Scope;
        IsPreview = query.TryGetValue("IsPreview", out var preview) && preview is true;
        _addAction = query.TryGetValue("AddAction", out var action) ? action as Func<Task> : null;
        _dismissAction = query.TryGetValue("DismissAction", out var dismiss) ? dismiss as Func<Task> : null;
        _exitShopAction = query.TryGetValue("ExitShopAction", out var exit) ? exit as Func<Task> : null;
        _canExitShop = query.TryGetValue("CanExitShop", out var canExit) ? canExit as Func<bool> : null;
        _header = query.TryGetValue("ShopHeader", out var header) && header is CatalogDetailHeader info && info.ShopId == CatalogItem?.ShopId ? info : null;
        _shopCartAction = query.TryGetValue("ShopCartAction", out var cart) ? cart as Func<Task> : null;
        _readShopCartCount = query.TryGetValue("ReadShopCartCount", out var count) ? count as Func<int> : null;
        _canEditShopCart = query.TryGetValue("CanEditShopCart", out var enabled) ? enabled as Func<bool> : null;
        RefreshShopHeader();
    }

    private void RefreshShopHeader()
    {
        ShopCartCount = CanEditShopCart ? Math.Max(0, _readShopCartCount?.Invoke() ?? 0) : 0;
        foreach (var name in new[] { nameof(IsShopProduct), nameof(DetailShopId), nameof(HeaderName), nameof(HeaderLogo),
            nameof(HeaderAccent), nameof(UseHeaderInitial), nameof(HeaderInitial), nameof(CanEditShopCart), nameof(DetailCustomerName), nameof(CanExitShop),
            nameof(CanOpenPrivateMessages), nameof(DetailUnreadCount), nameof(HasDetailUnreadMessages), nameof(DetailUnreadBadgeText) })
            OnPropertyChanged(name);
    }
    [RelayCommand]
    private Task ViewPrivateMessagesAsync() => CanOpenPrivateMessages ? NavigationService.NavigateToAsync("Notifications") : Task.CompletedTask;
    private void CustomerChanged()
    {
        if (Application.Current?.Dispatcher is { IsDispatchRequired: true } dispatcher) dispatcher.Dispatch(RefreshShopHeader);
        else RefreshShopHeader();
    }
    [RelayCommand]
    private async Task ViewShopCartAsync()
    {
        if (!CanEditShopCart) { Message = "请先登录，或返回所属店铺的商品列表重新打开详情。"; return; }
        await _shopCartAction();
    }

    partial void OnCatalogItemChanged(CatalogItem value)
    {
        if (_observedItem is not null) _observedItem.PropertyChanged -= ItemChanged;
        _observedItem = _observing ? value : null;
        if (_observedItem is not null) _observedItem.PropertyChanged += ItemChanged;
        OnPropertyChanged(nameof(PromotionDetails));
    }
    public void ActivateDetails()
    {
        _observing = true; OnCatalogItemChanged(CatalogItem);
        if (_customers is not null && !_watchingCustomer) { _customers.Changed += CustomerChanged; _watchingCustomer = true; }
        RefreshShopHeader();
    }
    public void DeactivateDetails()
    {
        _observing = false; OnCatalogItemChanged(CatalogItem);
        if (_watchingCustomer) { _customers.Changed -= CustomerChanged; _watchingCustomer = false; }
    }
    public void RefreshPromotionDetails() => OnPropertyChanged(nameof(PromotionDetails));
    private void ItemChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(CatalogItem.BenefitTags) or nameof(CatalogItem.Variants))
            OnPropertyChanged(nameof(PromotionDetails));
    }

    [RelayCommand]
    private async Task AddCatalogItemAsync()
    {
        if (CatalogItem is null)
        {
            return;
        }
        if (_addAction is not null)
        {
            await _addAction();
            RefreshShopHeader();
            return;
        }
        if (CatalogItem.ShopId > 0 || CatalogItem.Bundle is not null)
        {
            Message = "请返回所属店铺的商品列表重新打开详情后加购。";
            return;
        }

        var basket = await _appEnvironmentService.BasketService.GetBasketAsync();
        if (basket is not null)
        {
            basket.AddItemToBasket(
                new BasketItem
                {
                    ProductId = CatalogItem.Id,
                    ProductKey = CatalogItem.ProductKey,
                    ShopKey = CatalogItem.ShopKey,
                    ShopId = CatalogItem.ShopId,
                    ProductName = CatalogItem.Name,
                    PictureUrl = CatalogItem.PictureUri,
                    UnitPrice = CatalogItem.Price,
                    Quantity = 1
                });

            var basketUpdate = await _appEnvironmentService.BasketService.UpdateBasketAsync(basket);

            WeakReferenceMessenger.Default
                .Send(new ProductCountChangedMessage(basketUpdate.ItemCount));

            await NavigationService.PopAsync();
        }
    }

    [RelayCommand]
    private async Task DismissAsync()
    {
        if (!IsPreview && _dismissAction is not null) await _dismissAction();
        else await NavigationService.PopAsync();
    }
    [RelayCommand]
    private async Task ExitShopAsync()
    {
        if (CanExitShop) await _exitShopAction();
    }
}
