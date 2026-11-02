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
    private readonly ObservableCollectionEx<CatalogBrandSelectionViewModel> _brands = new();

    private readonly ObservableCollectionEx<CatalogItem> _products = new();
    private readonly ObservableCollection<string> _productNames = new();
    private readonly ObservableCollection<string> _searchFields = new() { "商品", "品牌", "店铺", "类别" };
    private readonly ObservableCollectionEx<CatalogTypeSelectionViewModel> _types = new();
    private IReadOnlyList<CatalogItem> _searchableProducts = Array.Empty<CatalogItem>();
    private readonly SemaphoreSlim _headerRefreshLock = new(1, 1);
    private readonly IShopService _shopService;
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

    [ObservableProperty] private string _shopLogo = "jiatingyuan_catalog.svg";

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
        IUserFeedbackService? feedbackService = null)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _settingsService = settingsService;
        _shopService = shopService!;
        _feedbackService = feedbackService ?? new UserFeedbackService();

        _products = new ObservableCollectionEx<CatalogItem>();
        _brands = new ObservableCollectionEx<CatalogBrandSelectionViewModel>();
        _types = new ObservableCollectionEx<CatalogTypeSelectionViewModel>();

        WeakReferenceMessenger.Default
            .Register<CatalogViewModel, ProductCountChangedMessage>(
                this,
                (_, message) =>
                {
                    BadgeCount = Math.Max(0, message.Value);
                });

        WeakReferenceMessenger.Default
            .Register<CatalogViewModel, NotificationCountChangedMessage>(
                this,
                (_, message) =>
                {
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

    public override async Task InitializeAsync()
    {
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
                _catalogLoaded = products.Length > 0;
                if (!_catalogLoaded)
                {
                    System.Diagnostics.Debug.WriteLine("[CatalogRetry] Catalog returned zero products; scheduling retry");
                    throw new InvalidOperationException("Catalog returned no products while the backend is starting.");
                }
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
                await RefreshHeaderAsync();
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
        _feedbackService.SetConnectionState(true);
        if (!_catalogLoaded)
        {
            _feedbackService.SetConnectionState(false);
            return;
        }

        await _headerRefreshLock.WaitAsync();
        try
        {
            var authToken = string.Empty;
            try
            {
                authToken = await _appEnvironmentService.IdentityService.GetAuthTokenAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Catalog] Unable to read authentication state: {ex}");
            }

            var hasToken = !string.IsNullOrWhiteSpace(authToken);
            IsAuthenticated = false;
            // Guests have no username. Their role is shown only on the profile page.
            CustomerName = string.Empty;

            if (hasToken)
            {
                try
                {
                    var userInfo = await _appEnvironmentService.IdentityService.GetUserInfoAsync();
                    IsAuthenticated = !userInfo.IsGuest && !string.IsNullOrWhiteSpace(userInfo.UserId);
                    CustomerName = userInfo.IsGuest ? string.Empty : GetCustomerName(userInfo);
                    (Shell.Current as AppShell)?.SetAuthenticationState(IsAuthenticated);
                    var managementTab = ManagementNavigationPolicy.GetTab(userInfo.Roles);
                    (Shell.Current as AppShell)?.SetPlatformAdmin(managementTab == ManagementTab.Maintenance);
                    (Shell.Current as AppShell)?.SetShopAdmin(managementTab == ManagementTab.Operations);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Catalog] Unable to read customer name: {ex}");
                }
            }

            // 游客令牌也会存在，但不能让顶部按钮显示为“退出登录”。
            (Shell.Current as AppShell)?.SetAuthenticationState(IsAuthenticated);

            try
            {
                var basket = await _appEnvironmentService.BasketService.GetBasketAsync();
                BadgeCount = Math.Max(0, basket?.ItemCount ?? 0);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Catalog] Unable to refresh basket count: {ex}");
                BadgeCount = 0;
            }
        }
        finally
        {
            _feedbackService.SetConnectionState(false);
            _headerRefreshLock.Release();
        }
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

    [RelayCommand]
    private async Task ViewCatalogItemAsync(CatalogItem catalogItem)
    {
        SelectedProduct = null;

        if (catalogItem is null)
        {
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
        await LoadPageAsync(0, true);

        // Keep the existing public catalog endpoint as a fallback for guests. This
        // handles deployments where the new paginated route is unavailable or
        // returns an empty page while the public catalog route still has data.
        if (_products.Count == 0 && string.IsNullOrWhiteSpace(BarcodeText) && SelectedBrand is null && SelectedType is null)
        {
            var products = (await _appEnvironmentService.CatalogService.GetCatalogAsync()).ToArray();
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
        if (_isLoadingPage) return;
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
            var page = await _appEnvironmentService.CatalogService.GetCatalogPageAsync(
                search, searchField, SelectedBrand?.Id, SelectedType?.Id, pageIndex, PageSize);
            var data = page.Data ?? new List<CatalogItem>();
            if (replace) _products.ReloadData(data); else foreach (var item in data) _products.Add(item);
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
        finally { _isLoadingPage = false; }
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
            await _appEnvironmentService.IdentityService.SignOutAsync();
            NavigationService.SetAuthenticationState(false);
            IsAuthenticated = false;
            CustomerName = string.Empty;
            (Shell.Current as AppShell)?.SetPlatformAdmin(false);
            OnPropertyChanged(nameof(AccountActionText));
            return;
        }

        NavigationService.SetAuthenticationState(false);
        await NavigationService.NavigateToAsync(_appEnvironmentService.IdentityService.HasRegisteredAccountForMachine ? "//Login" : "Registration");
    }
}

public class CatalogBrandSelectionViewModel : SelectionViewModel<CatalogBrand>
{
}

public class CatalogTypeSelectionViewModel : SelectionViewModel<CatalogType>
{
}
