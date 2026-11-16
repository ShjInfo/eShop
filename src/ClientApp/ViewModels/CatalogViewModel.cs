#nullable enable
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Navigation;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class CatalogViewModel : ViewModelBase
{
    public CatalogViewModel(IAppEnvironmentService appEnvironmentService, INavigationService navigationService)
        : this(appEnvironmentService, new SettingsService(), navigationService) { }
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly ISettingsService _settingsService;
    private readonly IPlatformMessageService? _messages;
    private readonly ShopRegistrationService? _shopRegistration;
    private string? _notificationSubject;
    private bool _refreshingNotifications;
    private readonly ObservableCollectionEx<CatalogBrandSelectionViewModel> _brands = new();

    private readonly ObservableCollectionEx<CatalogItem> _products = new();
    private readonly ObservableCollection<string> _productNames = new();
    private readonly ObservableCollection<string> _searchFields = new() { "商品", "品牌", "店铺", "类别" };
    private readonly ObservableCollectionEx<CatalogTypeSelectionViewModel> _types = new();
    private IReadOnlyList<CatalogItem> _searchableProducts = Array.Empty<CatalogItem>();
    private readonly SemaphoreSlim _headerRefreshLock = new(1, 1);
    private readonly IShopService _shopService;
    private readonly IShopContext? _shopContext;
    private readonly IShopWorkspaceService? _shopDirectory;
    private readonly IStoreCommerceService? _storeCommerce;
    private int? _requestedShopId;
    private int? _requestedProductId;
    private int? _linkedProductId;
    private bool _selectingLinkedShop;
    private int _pageRequest;
    private int? _publishedShopId;
    private readonly IUserFeedbackService _feedbackService;
    public ObservableCollection<FilterGroupConfiguration> FilterGroups { get; } = new();


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBasketItems))]
    [NotifyPropertyChangedFor(nameof(BasketBadgeText))]
    private int _badgeCount;

    [ObservableProperty] private string _barcodeText = string.Empty;

    [ObservableProperty] private string _customerName = string.Empty;

    [ObservableProperty] private bool _isAuthenticated;
    [ObservableProperty] private bool _isConnecting;
    [RelayCommand] private void CancelConnection() => IsConnecting = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotifications))]
    [NotifyPropertyChangedFor(nameof(NotificationBadgeText))]
    private int _notificationCount;

    // 源文件是 jiatingyuan_catalog.svg，构建期会栅格化成 PNG；引用必须写 .png，否则顶栏店铺 logo 空白。
    [ObservableProperty] private string _shopLogo = "jiatingyuan_catalog.png";

    [ObservableProperty] private string _shopName = "佳庭源";

    [ObservableProperty] private string _selectedSearchField = "商品";

    partial void OnBarcodeTextChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            RestoreSearchableProducts();
            return;
        }

        _searchReturnedNoResults = false;
    }

    private bool _initialized;
    private bool _catalogLoaded;
    private bool _supplementalLoaded;
    private bool _searchReturnedNoResults;
    private bool _connectionDialogShown;
    private int _retryLoopRunning;
    private int _initializationAttempts;
    private const int PageSize = 20;
    private int _pageIndex;
    private long _totalItems;
    private bool _isLoadingPage;

    [ObservableProperty] private bool _hasMoreItems;

    [ObservableProperty] private bool _isFiltering;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFilter))]
    [NotifyCanExecuteChangedFor(nameof(ApplyFilterCommand))]
    private CatalogBrand? _selectedBrand;

    [ObservableProperty] private CatalogItem? _selectedProduct;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFilter))]
    [NotifyCanExecuteChangedFor(nameof(ApplyFilterCommand))]
    private CatalogType? _selectedType;

    public CatalogViewModel(
        IAppEnvironmentService appEnvironmentService,
        ISettingsService settingsService,
        INavigationService navigationService = null!,
        IShopService? shopService = null,
        IUserFeedbackService? feedbackService = null, IPlatformMessageService? messages = null,
        ShopRegistrationService? shopRegistration = null, IShopContext? shopContext = null,
        IShopWorkspaceService? shopDirectory = null, IStoreCommerceService? storeCommerce = null)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _settingsService = settingsService;
        _messages = messages;
        _shopRegistration = shopRegistration;
        _shopService = shopService!;
        _shopContext = shopContext;
        _shopDirectory = shopDirectory;
        _storeCommerce = storeCommerce ?? shopDirectory as IStoreCommerceService;
        if (_shopContext is not null) _shopContext.ShopChanged += OnShopChanged;
        _feedbackService = feedbackService ?? new UserFeedbackService();

        _products = new ObservableCollectionEx<CatalogItem>();
        _brands = new ObservableCollectionEx<CatalogBrandSelectionViewModel>();
        _types = new ObservableCollectionEx<CatalogTypeSelectionViewModel>();

        WeakReferenceMessenger.Default
            .Register<CatalogViewModel, ProductCountChangedMessage>(
                this,
                (_, message) =>
                {
                    if (_shopContext?.CurrentShopId is null) BadgeCount = Math.Max(0, message.Value);
                });

        WeakReferenceMessenger.Default
            .Register<CatalogViewModel, NotificationCountChangedMessage>(
                this,
                (_, message) =>
                {
                    if (message.Subject is null || message.Subject == _notificationSubject)
                        NotificationCount = Math.Max(0, message.Value);
                });
    }

    public bool CanFilter => SelectedBrand is not null || SelectedType is not null;

    public string AccountActionText => IsAuthenticated ? "退出登录" : (_appEnvironmentService.IdentityService.HasRegisteredAccountForMachine ? "登录" : "注册");

    public void SetAuthenticationState(bool isAuthenticated)
    {
        IsAuthenticated = isAuthenticated;
    }

    public bool HasBasketItems => BadgeCount > 0;

    public string BasketBadgeText => FormatBadgeCount(BadgeCount);

    public bool HasNotifications => NotificationCount > 0;

    public async Task RefreshNotificationCountAsync(CancellationToken ct = default)
    {
        if (_messages is null || _refreshingNotifications) return;
        _refreshingNotifications = true;
        try
        {
            var user = await _appEnvironmentService.IdentityService.GetUserInfoAsync();
            var subject = user.IsGuest ? null : user.UserId;
            if (_notificationSubject != subject) { _notificationSubject = subject; NotificationCount = 0; }
            if (string.IsNullOrWhiteSpace(subject)) return;
            var result = await _messages.GetUnreadMessageCountAsync(ct);
            ct.ThrowIfCancellationRequested();
            var current = await _appEnvironmentService.IdentityService.GetUserInfoAsync();
            if (!current.IsGuest && current.UserId == subject) NotificationCount = Math.Max(0, result.Count);
            else { _notificationSubject = null; NotificationCount = 0; }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException) { }
        finally { _refreshingNotifications = false; }
    }

    public string NotificationBadgeText => FormatBadgeCount(NotificationCount);

    private static string FormatBadgeCount(int count) => count > 99 ? "..." : count.ToString();

    public IReadOnlyList<CatalogItem> Products => _products;

    public IList<string> ProductNames => _productNames;

    public IList<string> SearchFields => _searchFields;

    public string BrandFilterTitle => $"品牌（{Brands.Count}）";

    public string TypeFilterTitle => $"类别（{Types.Count}）";

    [RelayCommand]
    private void SelectSearchField(string field)
    {
        if (!string.IsNullOrWhiteSpace(field))
        {
            SelectedSearchField = field;
        }
    }

    private void RefreshProductNames()
    {
        _productNames.Clear();
        foreach (var name in _searchableProducts
                     .Select(product => product.Name)
                     .Where(name => !string.IsNullOrWhiteSpace(name))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _productNames.Add(name);
        }

        OnPropertyChanged(nameof(ProductNames));
    }

    public IReadOnlyList<CatalogBrandSelectionViewModel> Brands => _brands;

    public IReadOnlyList<CatalogTypeSelectionViewModel> Types => _types;

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _requestedShopId = ShopContext.ReadShopId(query);
        _requestedProductId = query.TryGetValue("productId", out var value) &&
            int.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out var id) && id > 0
            ? id
            : null;
    }

    private async void OnShopChanged(object? sender, EventArgs args)
    {
        if (_shopContext?.CurrentShop is { } shop) ShopName = shop.Name;
        ClearShopProducts();
        if (_selectingLinkedShop) return;
        _linkedProductId = null;
        try { await Task.WhenAll(LoadFirstPageAsync(), RefreshBasketCountAsync()); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private void ClearShopProducts()
    {
        _publishedShopId = null;
        _products.Clear();
        _searchableProducts = [];
        RefreshProductNames();
        HasMoreItems = false;
        OnPropertyChanged(nameof(Products));
    }

    public override async Task InitializeAsync()
    {
        if (_requestedShopId is int requestedShop && _shopContext is not null)
        {
            _requestedShopId = null;
            _linkedProductId = _requestedProductId;
            _requestedProductId = null;
            _selectingLinkedShop = true;
            try
            {
                await _shopContext.SetShopAsync(requestedShop);
            }
            finally { _selectingLinkedShop = false; }

            if (_shopContext.CurrentShopId == requestedShop)
                await Task.WhenAll(LoadFirstPageAsync(), RefreshBasketCountAsync());
        }
        if (_shopContext?.CurrentShopId is int shopId)
        {
            if (_publishedShopId != shopId && !_isLoadingPage) await LoadFirstPageAsync();
            return;
        }
        System.Diagnostics.Debug.WriteLine($"[CatalogRetry] InitializeAsync entered initialized={_initialized} loaded={_catalogLoaded}");
        if (_initialized && _catalogLoaded && _supplementalLoaded)
        {
            return;
        }

        _initialized = true;
        _feedbackService.SetConnectionState(true);
        System.Diagnostics.Debug.WriteLine("[CatalogRetry] Connection feedback shown; loading first catalog page");
        await IsBusyFor(
            async () =>
            {
              try
              {
                // Get Catalog, Brands and Types
                var products = _catalogLoaded
                    ? _products.ToArray()
                    : await LoadFirstPageAsync();
                System.Diagnostics.Debug.WriteLine($"[CatalogRetry] Catalog request completed products={products.Length}");
                // Product data is the primary Catalog payload. Optional filter
                // or header services must not make a usable catalog look offline.
                _catalogLoaded = true;
                if (_shopService is not null)
                {
                    FilterGroups.Clear();
                    var filterGroups = await _shopService.GetFilterConfigurationAsync();
                    foreach (var group in filterGroups ?? Array.Empty<FilterGroupConfiguration>()) FilterGroups.Add(group);
                }
                var brands = await _appEnvironmentService.CatalogService.GetCatalogBrandAsync();
                var types = await _appEnvironmentService.CatalogService.GetCatalogTypeAsync();

                var catalogProducts = products.ToArray();
                _searchableProducts = catalogProducts;
                RefreshProductNames();
                _brands.ReloadData(brands.Select(x => new CatalogBrandSelectionViewModel {Value = x}));
                _types.ReloadData(types
                    .OrderBy(x => x.DisplayOrder)
                    .ThenBy(x => x.Type)
                    .Select(x => new CatalogTypeSelectionViewModel {Value = x}));
                OnPropertyChanged(nameof(BrandFilterTitle));
                OnPropertyChanged(nameof(TypeFilterTitle));

                _initializationAttempts = 0;
                _supplementalLoaded = true;
                _feedbackService.SetConnectionState(false);
                System.Diagnostics.Debug.WriteLine("[CatalogRetry] Catalog ready; connection feedback closed");
              }
              catch (Exception ex)
              {
                System.Diagnostics.Debug.WriteLine($"[CatalogRetry] Initialization failed attempt={_initializationAttempts + 1}: {ex.GetType().Name}: {ex.Message}");
                _feedbackService.SetConnectionState(false);
                System.Diagnostics.Debug.WriteLine($"[Catalog] Initialization failed: {ex}");
                if (_catalogLoaded && _products.Count > 0)
                {
                    _initialized = false;
                    _ = RetryUntilCatalogReadyAsync();
                    return;
                }
                if (++_initializationAttempts < 4)
                {
                    _initialized = false;
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    await InitializeAsync();
                }
                else if (!_connectionDialogShown)
                {
                    _connectionDialogShown = true;
                    _feedbackService.Publish(FeedbackLevel.Error, "连接异常", "暂时无法连接后台，系统会在页面恢复或下次操作时重试。");
                    _ = RetryUntilCatalogReadyAsync();
                }
              }
            });
    }

    private async Task RetryUntilCatalogReadyAsync()
    {
        if (Interlocked.Exchange(ref _retryLoopRunning, 1) == 1) return;
        System.Diagnostics.Debug.WriteLine("[CatalogRetry] Retry loop started");
        try
        {
            var delay = TimeSpan.FromSeconds(2);
            while (!_catalogLoaded || !_supplementalLoaded)
            {
                await Task.Delay(delay);
                System.Diagnostics.Debug.WriteLine($"[CatalogRetry] Retrying after {delay.TotalSeconds:0}s");
                _initialized = false;
                _initializationAttempts = 0;
                await InitializeAsync();
                System.Diagnostics.Debug.WriteLine($"[CatalogRetry] Retry completed loaded={_catalogLoaded} products={_products.Count}");
                if (_catalogLoaded && _supplementalLoaded) break;
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
            }
        }
        finally
        {
            Interlocked.Exchange(ref _retryLoopRunning, 0);
            if (_catalogLoaded)
            {
                _connectionDialogShown = false;
                _feedbackService.SetConnectionState(false);
                System.Diagnostics.Debug.WriteLine("[CatalogRetry] Retry loop finished; connection feedback closed");
            }
        }
    }

    public async Task RefreshHeaderAsync()
    {
        if (_catalogLoaded)
            _feedbackService.SetConnectionState(true);

        await _headerRefreshLock.WaitAsync();
        try
        {
            var identity = _appEnvironmentService.IdentityService;
            try
            {
                await identity.RefreshSessionAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Catalog] Session recovery failed: {ex.GetType().Name}.");
                if (identity.RequiresSignIn)
                {
                    IsAuthenticated = false;
                    CustomerName = string.Empty;
                    NavigationService?.SetAuthenticationState(false);
                    OnPropertyChanged(nameof(AccountActionText));
                }
                return;
            }

            var userInfo = await identity.GetUserInfoAsync();
            IsAuthenticated = !userInfo.IsGuestIdentity && !string.IsNullOrWhiteSpace(userInfo.UserId);
            CustomerName = IsAuthenticated ? GetCustomerName(userInfo) : string.Empty;
            if (Shell.Current is AppShell shell)
            {
                shell.ApplySession(userInfo);
                if (IsAuthenticated && ManagementNavigationPolicy.GetTab(userInfo.Roles) == ManagementTab.None && _shopRegistration is not null)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        var staff = await _shopRegistration.GetOperationsDirectoryAsync(timeout.Token);
                        if (IsAuthenticated && staff.Count > 0) shell.SetShopAdmin(true, staffOnly: true);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Catalog] Shop staff lookup failed: {ex.GetType().Name}.");
                    }
                }
            }

            // 游客令牌也会存在，但不能让顶部按钮显示为“退出登录”。
            OnPropertyChanged(nameof(AccountActionText));
            (Shell.Current as AppShell)?.SetAuthenticationState(IsAuthenticated);

            if (!_catalogLoaded)
                return;

            await RefreshBasketCountAsync();
        }
        finally
        {
            _feedbackService.SetConnectionState(false);
            _headerRefreshLock.Release();
        }
        await RefreshNotificationCountAsync();
    }

    private async Task ShowConnectionDialogAsync()
    {
        try
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Application.Current?.Windows.FirstOrDefault()?.Page is { } page)
                {
                    await page.DisplayAlertAsync("连接异常", "暂时无法连接后台服务，页面会保留并在下次刷新时重试。", "知道了");
                }
                System.Diagnostics.Debug.WriteLine("[Connection] Backend unavailable; keeping ClientApp open for retry.");
            });
        }
        finally { _connectionDialogShown = false; }
    }

    partial void OnIsAuthenticatedChanged(bool value)
    {
        OnPropertyChanged(nameof(AccountActionText));
    }

    private static string GetCustomerName(UserInfo? userInfo)
    {
        if (!string.IsNullOrWhiteSpace(userInfo?.Name))
        {
            return userInfo.Name.Trim();
        }

        if (!string.IsNullOrWhiteSpace(userInfo?.PreferredUsername))
        {
            return userInfo.PreferredUsername.Trim();
        }

        if (!string.IsNullOrWhiteSpace(userInfo?.Email))
        {
            return userInfo.Email.Trim();
        }

        return string.Empty;
    }

    private async Task RefreshBasketCountAsync()
    {
        var shopId = _shopContext?.CurrentShopId;
        try
        {
            var count = shopId is int id && _storeCommerce is not null
                ? (await _storeCommerce.GetStoreCartAsync(id, CancellationToken.None)).Items.Sum(item => item.Quantity)
                : (await _appEnvironmentService.BasketService.GetBasketAsync())?.ItemCount ?? 0;
            if (shopId == _shopContext?.CurrentShopId) BadgeCount = Math.Max(0, count);
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"[Catalog] Unable to refresh basket count: {error}");
            if (shopId == _shopContext?.CurrentShopId) BadgeCount = 0;
        }
    }

    [RelayCommand]
    private Task BrowseShopsAsync() => NavigationService.NavigateToAsync("ShopWorkspace",
        new Dictionary<string, object> { ["manage"] = false });

    [RelayCommand]
    private async Task ViewCatalogItemAsync(CatalogItem catalogItem)
    {
        SelectedProduct = null;

        if (catalogItem is null)
        {
            return;
        }

        if (_shopContext?.CurrentShopId is int shopId)
        {
            if (catalogItem.ShopId == shopId)
                await NavigationService.NavigateToAsync("ShopWorkspace", new Dictionary<string, object>
                { ["shopId"] = shopId, ["productId"] = catalogItem.Id });
            return;
        }

        await NavigationService.NavigateToAsync(
            "ViewCatalogItem",
            new Dictionary<string, object> {["CatalogItem"] = catalogItem});
    }

    [RelayCommand]
    private void Filter()
    {
        IsFiltering = !IsFiltering;
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        _linkedProductId = null;
        await LoadFirstPageAsync();
    }

    public void RestoreCatalogAfterNoResults()
    {
        if (!_searchReturnedNoResults)
        {
            return;
        }

        BarcodeText = string.Empty;
    }

    private void RestoreSearchableProducts()
    {
        _ = LoadFirstPageAsync();
        _searchReturnedNoResults = false;
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!HasMoreItems || _isLoadingPage || IsBusy) return;
        await LoadPageAsync(_pageIndex + 1, false);
    }

    private async Task<CatalogItem[]> LoadFirstPageAsync()
    {
        var shopId = _shopContext?.CurrentShopId;
        await LoadPageAsync(0, true);
        if (shopId is not null || _shopContext?.CurrentShopId is not null) return _products.ToArray();

        // Keep the existing public catalog endpoint as a fallback for guests. This
        // handles deployments where the new paginated route is unavailable or
        // returns an empty page while the public catalog route still has data.
        if (_products.Count == 0 && string.IsNullOrWhiteSpace(BarcodeText) && SelectedBrand is null && SelectedType is null)
        {
            var products = (await _appEnvironmentService.CatalogService.GetCatalogAsync()).ToArray();
            if (_shopContext?.CurrentShopId is not null) return _products.ToArray();
            _products.ReloadData(products);
            _pageIndex = 0;
            _totalItems = products.Length;
            HasMoreItems = false;
            _searchableProducts = products;
            RefreshProductNames();
            OnPropertyChanged(nameof(Products));
            _searchReturnedNoResults = products.Length == 0;
        }

        return _products.ToArray();
    }

    private async Task LoadPageAsync(int pageIndex, bool replace)
    {
        var shopId = _shopContext?.CurrentShopId;
        if (_isLoadingPage && (!replace || shopId is null)) return;
        var request = ++_pageRequest;
        _isLoadingPage = true;
        try
        {
            var search = string.IsNullOrWhiteSpace(BarcodeText) ? null : BarcodeText.Trim();
            var searchField = SelectedSearchField switch
            {
                "品牌" => "brand",
                "店铺" => "shop",
                "类别" => "type",
                _ => "product"
            };
            var page = shopId is int id
                ? await LoadShopPageAsync(id, pageIndex, search)
                : await _appEnvironmentService.CatalogService.GetCatalogPageAsync(
                    search, searchField, SelectedBrand?.Id, SelectedType?.Id, pageIndex, PageSize);
            if (request != _pageRequest || shopId != _shopContext?.CurrentShopId) return;
            var data = page.Data ?? new List<CatalogItem>();
            if (replace) _products.ReloadData(data); else foreach (var item in data) _products.Add(item);
            _publishedShopId = shopId;
            _pageIndex = page.PageIndex;
            _totalItems = page.Count;
            HasMoreItems = _products.Count < _totalItems && data.Count > 0;
            _searchableProducts = _products.ToArray();
            RefreshProductNames();
            // Keep the binding valid even when a platform CollectionView does not
            // observe the Reset notification from ObservableCollectionEx.
            OnPropertyChanged(nameof(Products));
            _searchReturnedNoResults = replace && data.Count == 0;
        }
        finally { if (request == _pageRequest) _isLoadingPage = false; }
    }

    private async Task<CatalogRoot> LoadShopPageAsync(int shopId, int pageIndex, string? search)
    {
        var directory = _shopDirectory ?? throw new InvalidOperationException("店铺目录服务未配置。");
        var page = _linkedProductId is int productId
            ? await directory.GetStoreProductsAsync(shopId, false, pageIndex, null, CancellationToken.None,
                null, null, null, null, productId)
            : await directory.GetStoreProductsAsync(shopId, false, pageIndex, search, CancellationToken.None,
                null, SelectedType?.Type, SelectedBrand?.Brand, null);
        return new CatalogRoot
        {
            PageIndex = page.PageIndex, PageSize = page.PageSize, Count = (int)Math.Min(int.MaxValue, page.Count),
            Data = page.Data.Select(product => new CatalogItem
            {
                Id = product.Id, ProductKey = product.ProductKey, ShopId = shopId, Name = product.Name,
                Description = product.Description, Price = product.Price, AvailableStock = product.AvailableStock,
                CatalogTypeId = product.CatalogTypeId, CatalogBrandId = product.CatalogBrandId, Tags = product.Tags
            }).ToList()
        };
    }

    [RelayCommand]
    public void SelectCatalogBrand(CatalogBrand? selectedItem)
    {
        foreach (var brand in Brands)
        {
            var isSelection = brand.Value == selectedItem;

            if (!isSelection)
            {
                brand.Selected = false;
                continue;
            }

            if (brand.Selected)
            {
                SelectedBrand = null;
                brand.Selected = false;
                continue;
            }

            SelectedBrand = selectedItem;
            brand.Selected = true;
        }
    }

    public void SetBrandSelection(CatalogBrandSelectionViewModel selection, bool isSelected)
    {
        if (!isSelected)
        {
            selection.Selected = false;
            if (SelectedBrand == selection.Value)
            {
                SelectedBrand = null;
            }
            return;
        }

        foreach (var brand in Brands)
        {
            brand.Selected = brand == selection;
        }

        SelectedBrand = selection.Value;
    }

    [RelayCommand]
    public void SelectCatalogType(CatalogType? selectedItem)
    {
        foreach (var type in Types)
        {
            var isSelection = type.Value == selectedItem;

            if (!isSelection)
            {
                type.Selected = false;
                continue;
            }

            if (type.Selected)
            {
                SelectedType = null;
                type.Selected = false;
                continue;
            }

            SelectedType = selectedItem;
            type.Selected = true;
        }
    }

    public void SetTypeSelection(CatalogTypeSelectionViewModel selection, bool isSelected)
    {
        if (!isSelected)
        {
            selection.Selected = false;
            if (SelectedType == selection.Value)
            {
                SelectedType = null;
            }
            return;
        }

        foreach (var type in Types)
        {
            type.Selected = type == selection;
        }

        SelectedType = selection.Value;
    }

    [RelayCommand]
    private async Task ApplyFilterAsync()
    {
        await IsBusyFor(
            async () =>
            {
                await LoadFirstPageAsync();

                IsFiltering = false;
            });
    }

    [RelayCommand]
    private async Task ClearFilterAsync()
    {
        await IsBusyFor(
            async () =>
            {
                SelectCatalogBrand(default);
                SelectCatalogType(default);
                await LoadFirstPageAsync();
                IsFiltering = false;
            });
    }

    [RelayCommand]
    private async Task ViewBasket()
    {
        await NavigationService.NavigateToAsync("Basket");
    }

    [RelayCommand]
    private Task ViewNotificationsAsync()
    {
        return NavigationService.NavigateToAsync("Notifications");
    }

    [RelayCommand]
    private async Task SwitchAccountAsync()
    {
        if ((Shell.Current as AppShell)?.IsAuthenticated == true)
        {
            if (!await _appEnvironmentService.IdentityService.SignOutAsync()) return;
            NavigationService.SetAuthenticationState(false);
            IsAuthenticated = false;
            CustomerName = string.Empty;
            (Shell.Current as AppShell)?.SetPlatformAdmin(false);
            (Shell.Current as AppShell)?.SetShopAdmin(false);
            WeakReferenceMessenger.Default.Send(new UserProfileUpdatedMessage());
            OnPropertyChanged(nameof(AccountActionText));
            return;
        }

        NavigationService.SetAuthenticationState(false);
        var identity = _appEnvironmentService.IdentityService;
        await NavigationService.NavigateToAsync(identity.RequiresSignIn || identity.HasRegisteredAccountForMachine ? "//Login" : "Registration");
    }
}

public class CatalogBrandSelectionViewModel : SelectionViewModel<CatalogBrand>
{
}

public class CatalogTypeSelectionViewModel : SelectionViewModel<CatalogType>
{
}
