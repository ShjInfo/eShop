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
    private Func<Task<bool>> _tryAddAction;
    private Func<Guid[],Task<bool>> _tryAddSelectionAction;
    private CatalogItem _observedItem;
    private bool _observing = true;
    private readonly CustomerContext _customers;
    private CustomerContext.Scope _headerCustomerScope;
    private CatalogDetailHeader _header;
    private Func<Task> _shopCartAction;
    private Func<int> _readShopCartCount;
    private Func<bool> _canEditShopCart;
    private bool _watchingCustomer;
    private Func<Task> _enterShopAction;
    private Func<Task> _dismissAction;
    private Func<Task> _exitShopAction;
    private Func<bool> _canExitShop;
    public bool CanExitShop => !IsPreview && IsShopProduct && _exitShopAction is not null && _canExitShop?.Invoke() == true;
    private Func<bool> _canEnterShop;
    [ObservableProperty] private bool _isPreview;
    public bool CanEnterShop => IsPreview && IsShopProduct && _enterShopAction is not null && _canEnterShop?.Invoke() == true;
    public bool CanAddToCart => SelectedUnitPrice is not null && (!IsPreview || _tryAddAction is not null || _tryAddSelectionAction is not null);
    public string PreviewHint => IsShopProduct ? "选图与选型不会切店；点击大图下方按钮进入所属店铺" : "商品预览（暂无所属店铺信息）";
    public bool IsShopProduct => CatalogItem?.ShopId > 0;
    public bool IsBundle=>CatalogItem?.Bundle is not null;
    public string BundleContents=>CatalogItem?.Bundle?.Contents??"";
    public string AddCartCaption=>IsBundle?"整套加入购物车":"加入购物车";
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
    public string DetailUnreadBadgeText => eShop.Messages.MessageBadgeDisplay.Text(DetailUnreadCount);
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
        CustomerContext customers = null, Services.Shops.IShopWorkspaceService galleryService = null,
        Services.Shops.ShopRegistrationService reviewService = null) :
        base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _customers = customers;
        _galleryService = galleryService;
        _reviewService = reviewService;
    }

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        base.ApplyQueryAttributes(query);
        if (!query.ContainsKey("CatalogItem")) return;

        CatalogItem = query.ValueAs<CatalogItem>("CatalogItem");
        _headerCustomerScope = _customers?.Current.Scope;
        _selection = query.TryGetValue("DetailSelection", out var selection) && selection is CatalogDetailSelection choices ? choices : new();
        _addSelectionAction = query.TryGetValue("AddSelectionAction", out var selectedAdd) ? selectedAdd as Func<Guid[], Task> : null;
        _addAction = query.TryGetValue("AddAction", out var action) ? action as Func<Task> : null;
        _tryAddAction=query.TryGetValue("TryAddAction",out var tryAdd)?tryAdd as Func<Task<bool>>:null;
        _tryAddSelectionAction=query.TryGetValue("TryAddSelectionAction",out var trySelected)?trySelected as Func<Guid[],Task<bool>>:null;
        _dismissAction = query.TryGetValue("DismissAction", out var dismiss) ? dismiss as Func<Task> : null;
        _exitShopAction = query.TryGetValue("ExitShopAction", out var exit) ? exit as Func<Task> : null;
        _canExitShop = query.TryGetValue("CanExitShop", out var canExit) ? canExit as Func<bool> : null;
        _header = query.TryGetValue("ShopHeader", out var header) && header is CatalogDetailHeader info && info.ShopId == CatalogItem?.ShopId ? info : null;
        _shopCartAction = query.TryGetValue("ShopCartAction", out var cart) ? cart as Func<Task> : null;
        _readShopCartCount = query.TryGetValue("ReadShopCartCount", out var count) ? count as Func<int> : null;
        _canEditShopCart = query.TryGetValue("CanEditShopCart", out var enabled) ? enabled as Func<bool> : null;
        IsPreview = query.TryGetValue("IsPreview", out var preview) && preview is true;
        _enterShopAction = query.TryGetValue("EnterShopAction", out var enter) ? enter as Func<Task> : null;
        _canEnterShop = query.TryGetValue("CanEnterShop", out var canEnter) ? canEnter as Func<bool> : null;
        ConfigureChoices();
        RefreshShopHeader();
    }

    private void RefreshShopHeader()
    {
        ShopCartCount = CanEditShopCart ? Math.Max(0, _readShopCartCount?.Invoke() ?? 0) : 0;
        foreach (var name in new[] { nameof(IsShopProduct), nameof(DetailShopId), nameof(HeaderName), nameof(HeaderLogo),
            nameof(HeaderAccent), nameof(UseHeaderInitial), nameof(HeaderInitial), nameof(CanEditShopCart), nameof(DetailCustomerName),
            nameof(CanEnterShop), nameof(CanAddToCart), nameof(CanExitShop), nameof(PreviewHint),
            nameof(CanOpenPrivateMessages), nameof(DetailUnreadCount), nameof(HasDetailUnreadMessages), nameof(DetailUnreadBadgeText) })
            OnPropertyChanged(name);
        EnterShopCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand(CanExecute = nameof(CanEnterShop))]
    private async Task EnterShopAsync()
    {
        if (CanEnterShop) await _enterShopAction();
    }
    [RelayCommand]
    private Task ViewPrivateMessagesAsync() => CanOpenPrivateMessages ? NavigationService.NavigateToAsync("Notifications") : Task.CompletedTask;
    private void CustomerChanged()
    {
        void Refresh(){RefreshShopHeader();ResetReviewsForCustomer();}
        if (Application.Current?.Dispatcher is { IsDispatchRequired: true } dispatcher) dispatcher.Dispatch(Refresh);
        else Refresh();
    }
    [RelayCommand]
    private async Task ViewShopCartAsync()
    {
        if (!CanEditShopCart) { Message = "请先登录，或返回所属店铺的商品列表重新打开详情。"; return; }
        await _shopCartAction();
    }

    partial void OnCatalogItemChanged(CatalogItem value)
    {
        RefreshDetailRating();
        OnPropertyChanged(nameof(IsBundle));OnPropertyChanged(nameof(BundleContents));OnPropertyChanged(nameof(AddCartCaption));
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
        _ = LoadReviewsAsync(0,true);
    }
    public void DeactivateDetails()
    {
        _reviewCancellation?.Cancel(); ++_reviewVersion;
        ReviewsBusy=false;
        _galleryCancellation?.Cancel(); ++_galleryVersion; _loadingGallery = false;
        _observing = false; OnCatalogItemChanged(CatalogItem);
        if (_watchingCustomer) { _customers.Changed -= CustomerChanged; _watchingCustomer = false; }
    }
    public void RefreshPromotionDetails() => OnPropertyChanged(nameof(PromotionDetails));
    private void ItemChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if(args.PropertyName is nameof(CatalogItem.AverageRating) or nameof(CatalogItem.RatingDescription))RefreshDetailRating();
        if (args.PropertyName == nameof(CatalogItem.Variants)) ConfigureChoices();
        if (args.PropertyName == nameof(CatalogItem.DisplayPrice)) RefreshSelectionPrice();
        if (args.PropertyName is nameof(CatalogItem.BenefitTags) or nameof(CatalogItem.Variants))
            OnPropertyChanged(nameof(PromotionDetails));
    }

    [RelayCommand]
    private async Task AddCatalogItemAsync()
    {
        if (IsPreview && _tryAddAction is null && _tryAddSelectionAction is null) { Message = "本商品暂时无法加入购物车。"; return; }
        if(IsShopProduct&&_customers is not null&&!_customers.Current.Scope.IsAuthenticated)
        {Message="请先登录后再加入购物车。";return;}
        if(_tryAddAction is not null||_tryAddSelectionAction is not null)
        {
            RefreshSelectionPrice();
            if(SelectedUnitPrice is null){Message=SelectionProblem;return;}
            var added=HasOptions&&_tryAddSelectionAction is not null
                ? await _tryAddSelectionAction(_selection.ValueIds.ToArray())
                : _tryAddAction is not null&&await _tryAddAction();
            if(added&&(IsPreview?_headerCustomerScope is not null&&_customers.IsCurrent(_headerCustomerScope):IsHeaderSessionCurrent))await DismissAsync();
            else if(!added)Message="未能加入购物车，请核对页面提示后重试。";
            return;
        }
        if (HasOptions && _addSelectionAction is not null)
        {
            RefreshSelectionPrice();
            if (SelectedUnitPrice is null) { Message = SelectionProblem; return; }
            await _addSelectionAction(_selection.ValueIds.ToArray()); RefreshShopHeader(); return;
        }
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
        if (_dismissAction is not null) await _dismissAction();
        else await NavigationService.PopAsync();
    }
    [RelayCommand]
    private async Task ExitShopAsync()
    {
        if (CanExitShop) await _exitShopAction();
    }
}
