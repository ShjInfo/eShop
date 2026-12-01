#nullable enable
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Navigation;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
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
    private readonly CustomerContext _customers;
    private readonly bool _sharedCustomers;
    private CustomerContext.Scope _appliedCustomer;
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
    private int? _browsingShopId;
    private Task _shopReload = Task.CompletedTask;
    private bool _resettingScope;
    private long _focusRevision;
    [ObservableProperty] private CatalogItem? _focusedProduct;
    [ObservableProperty] private int _catalogScopeRevision;
    [ObservableProperty] private string _shopStatus = "";
    [ObservableProperty] private string _focusMessage = "";
    private bool _selectingLinkedShop;
    private int _pageRequest;
    private int? _publishedShopId;
    private int? _mallAfterShop;
    private int? _mallAfterProduct;
    private readonly IUserFeedbackService _feedbackService;
    public ObservableCollection<FilterGroupConfiguration> FilterGroups { get; } = new();
    public ObservableCollection<ShopDirectoryEntry> ShopResults { get; } = new();

    [ObservableProperty] private bool _showShopResults;
    [ObservableProperty] private string _shopSearchMessage = "";
    private long _shopSearchRequest;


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

    // 平台品牌图形标由 scripts/make-brand-assets.py 生成，构建期随 MauiImage 打包；引用必须写 .png。
    [ObservableProperty] private string _shopLogo = "jieshanghui_catalog.png";

    [ObservableProperty] private string _shopName = "";
    public bool IsShopMode => _shopContext?.CurrentShopId is not null;
    public bool IsPlatformMode => !IsShopMode;
    public bool CanOpenPos => _shopContext?.CurrentShop is { IsStaff: true } shop &&
        (shop.Role is null or "Owner" or "Cashier");
    public bool IsCashierMode => CanOpenPos && _browsingShopId != CurrentShopId;
    internal int? CurrentShopId => _shopContext?.CurrentShopId;

    [RelayCommand]
    private Task OpenPosAsync() =>
        CanOpenPos && _shopContext?.CurrentShop is { } shop
            ? NavigationService.NavigateToAsync("ShopPos", new Dictionary<string, object> { ["shopId"] = shop.Id, ["catalog"] = true })
            : Task.CompletedTask;
    public string PlatformName => "街商汇";
    public string ShopCover => _shopContext?.CurrentShop?.CoverImageUrl ?? ShopLogo;
    private StorefrontView? _storefront;
    private long _storefrontRequest;
    public bool CanEditStorefront => _shopContext?.CurrentShop is { CanManage: true } && _shopRegistration is not null;
    internal ShopDirectoryEntry? StorefrontShop => _shopContext?.CurrentShop;
    internal CustomerContext.Scope StorefrontCustomerScope => _customers.Current.Scope;
    internal bool MatchesStorefrontScope(int shop, CustomerContext.Scope customer) =>
        _shopContext?.CurrentShopId == shop && _customers.IsCurrent(customer);
    public string ShopInitial => string.IsNullOrEmpty(ShopName) ? "店" : System.Globalization.StringInfo.GetNextTextElement(ShopName);
    public ImageSource? StorefrontLogo => StorefrontImage(_storefront?.LogoKey, null);
    public ImageSource? StorefrontCover => StorefrontImage(_storefront?.CoverKey,
        _storefront is null || _storefront.Revision == Guid.Empty ? _shopContext?.CurrentShop?.CoverImageUrl : null);
    public bool UseShopInitial => _storefront?.LogoKey is null;
    public Color StorefrontAccent => Color.FromArgb(_storefront?.ThemeColor ?? "#155E63");
    public IReadOnlyList<StorefrontProduct> FeaturedProducts => _storefront?.Featured.Select(product => product with
        { PictureUri = _products.FirstOrDefault(item => item.Id == product.Id)?.PictureUri ?? "noimage.png" }).ToArray() ?? [];
    public bool HasFeaturedProducts => FeaturedProducts.Count > 0;
    internal void RefreshFeaturedPictures() => OnPropertyChanged(nameof(FeaturedProducts));
    public string SearchPlaceholder => IsShopMode ? "搜索本店商品" : "搜索商品、品牌或店铺";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShopIntroductionMaxLines))]
    [NotifyPropertyChangedFor(nameof(ShopIntroductionToggleText))]
    private bool _isShopIntroductionExpanded;
    public int ShopIntroductionMaxLines => IsShopIntroductionExpanded ? -1 : 2;
    public string ShopIntroductionToggleText => IsShopIntroductionExpanded ? "收起" : "展开";
    [RelayCommand] private void ToggleShopIntroduction() => IsShopIntroductionExpanded = !IsShopIntroductionExpanded;
    public string? ShopAnnouncement => _storefront is null || _storefront.Revision == Guid.Empty
        ? _shopContext?.CurrentShop?.Announcement : _storefront.Announcement;
    public bool HasShopAnnouncement => !string.IsNullOrWhiteSpace(ShopAnnouncement);
    public string ShopIntroduction => IsShopMode ? _shopContext?.CurrentShop?.Introduction?.Trim() ?? "" : "";
    public bool HasShopIntroduction => !string.IsNullOrWhiteSpace(ShopIntroduction);

    private ImageSource? StorefrontImage(Guid? key, string? legacy)
    {
        var url = key is { } image && _shopContext?.CurrentShopId is { } id
            ? _shopRegistration?.StorefrontImageUrl(id, image) : legacy;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? new UriImageSource { Uri = uri, CachingEnabled = true, CacheValidity = TimeSpan.FromMinutes(5) } : null;
    }

    [RelayCommand]
    private async Task OpenFeaturedAsync(StorefrontProduct product)
    {
        if (_shopContext?.CurrentShopId is not int shop || product is null) return;
        var customer = _customers.Current.Scope;
        await FocusShopProductAsync(shop, product.Id);
        if (MatchesStorefrontScope(shop, customer) && _products.FirstOrDefault(item => item.Id == product.Id) is { } item)
            await PreviewCatalogItemAsync(item);
    }

    private async Task RefreshStorefrontAsync()
    {
        if (_shopRegistration is null || _shopContext?.CurrentShopId is not int shop) return;
        var request = ++_storefrontRequest;
        try
        {
            var storefront = await _shopRegistration.ReadStorefrontAsync(shop, false, CancellationToken.None);
            if (request != _storefrontRequest || _shopContext.CurrentShopId != shop) return;
            _storefront = storefront;
            NotifyStorefront();
        }
        catch (Exception error) when (error is ShopOperationsRequestException or HttpRequestException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    private void NotifyStorefront()
    {
        OnPropertyChanged(nameof(CanEditStorefront));
        OnPropertyChanged(nameof(ShopInitial));
        OnPropertyChanged(nameof(StorefrontLogo));
        OnPropertyChanged(nameof(StorefrontCover));
        OnPropertyChanged(nameof(UseShopInitial));
        OnPropertyChanged(nameof(StorefrontAccent));
        OnPropertyChanged(nameof(FeaturedProducts));
        OnPropertyChanged(nameof(HasFeaturedProducts));
        OnPropertyChanged(nameof(ShopAnnouncement));
        OnPropertyChanged(nameof(HasShopAnnouncement));
        OnPropertyChanged(nameof(ShopIntroduction));
        OnPropertyChanged(nameof(HasShopIntroduction));
        OnPropertyChanged(nameof(SearchPlaceholder));
    }
    public string EmptyCatalogText => string.IsNullOrWhiteSpace(ShopStatus)
        ? (IsShopMode ? "本店暂无商品。" : "NO PRODUCTS FOUND")
        : ShopStatus;

    [ObservableProperty] private string _selectedSearchField = "商品";

    partial void OnBarcodeTextChanged(string value)
    {
        if (_resettingScope) return;
        if (string.IsNullOrWhiteSpace(value))
        {
            _shopSearchRequest++;
            ShowShopResults = false;
            ShopResults.Clear();
            ShopSearchMessage = "";
            RestoreSearchableProducts();
            return;
        }

        _searchReturnedNoResults = false;
    }

    private bool _initialized;
    private bool _catalogLoaded;
    private bool _supplementalLoaded;
    private bool _startupHeaderLoaded;
    private bool _shopStaffOnly;

    internal bool HasStartupHeader => _startupHeaderLoaded && _customers.IsCurrent(_appliedCustomer);
    internal bool CanUsePlatformCatalogSnapshot =>
        _customers.Current.Scope.Environment == _appliedCustomer.Environment &&
        _catalogLoaded && _supplementalLoaded && _requestedShopId is null && _shopContext?.CurrentShopId is null;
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
        IShopWorkspaceService? shopDirectory = null, IStoreCommerceService? storeCommerce = null, CustomerContext? customerContext = null)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _settingsService = settingsService;
        _customers = customerContext ?? new CustomerContext();
        _sharedCustomers = customerContext is not null;
        _appliedCustomer = _customers.Current.Scope;
        _customers.Changed += OnCustomerChanged;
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
                (recipient, message) =>
                {
                    if (_shopContext?.CurrentShopId is not null) return;
                    if (_sharedCustomers) _ = RefreshBasketCountAsync();
                    else BadgeCount = Math.Max(0, message.Value);
                });

        WeakReferenceMessenger.Default.Register<CatalogViewModel, ShopCatalogChangedMessage>(this,
            (recipient, message) =>
            {
                if (recipient._shopContext?.CurrentShopId == message.ShopId)
                {
                    recipient._publishedShopId = null;
                    ++recipient._pageRequest; // A response started before the save is stale too.
                    recipient._isLoadingPage = false;
                }
            });

        WeakReferenceMessenger.Default
            .Register<CatalogViewModel, NotificationCountChangedMessage>(
                this,
                (recipient, message) =>
                {
                    if (message.Subject is not null && message.Subject != _customers.Current.Scope.UserId) return;
                    if (_sharedCustomers) _ = RefreshNotificationCountAsync();
                    else NotificationCount = Math.Max(0, message.Value);
                });
    }

    private void OnCustomerChanged()
    {
        if (Application.Current?.Dispatcher is { IsDispatchRequired: true } dispatcher)
            dispatcher.Dispatch(ApplyCustomer);
        else
            ApplyCustomer();
    }

    private void ApplyCustomer()
    {
        var header = _customers.Current;
        var previous = _appliedCustomer;
        _appliedCustomer = header.Scope;
        if (previous != header.Scope)
        {
            _shopStaffOnly = false;
            _startupHeaderLoaded = false;
            if (_sharedCustomers && (previous.IsAuthenticated || previous.Environment != header.Scope.Environment))
                _shopContext?.ClearShop();
            (Shell.Current as AppShell)?.ApplySession(header.Scope.IsAuthenticated, header.Roles);
        }
        if (previous.Environment != header.Scope.Environment)
        {
            ClearShopProducts();
            _initialized = false;
            _supplementalLoaded = false;
            FilterGroups.Clear();
            _brands.Clear();
            _types.Clear();
            OnPropertyChanged(nameof(BrandFilterTitle));
            OnPropertyChanged(nameof(TypeFilterTitle));
        }
        IsAuthenticated = header.Scope.IsAuthenticated;
        CustomerName = header.Name;
        BadgeCount = _customers.GetBasketCount(_shopContext?.CurrentShopId);
        NotificationCount = header.UnreadCount;
    }

    private async Task<CustomerContext.Header?> ReadCustomerAsync(CancellationToken cancellationToken)
    {
        var expected = _customers.Current.Scope;
        var identity = _appEnvironmentService.IdentityService;
        var user = await identity.GetUserInfoAsync().WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_sharedCustomers || identity is not IdentityService)
            return _customers.TrySetIdentity(expected, user) ? _customers.Current : null;

        var header = _customers.Current;
        var userId = string.IsNullOrWhiteSpace(user.UserId) ? null : user.UserId;
        return header.Scope.Environment == expected.Environment && header.Scope.UserId == userId ? header : null;
    }

    public bool CanFilter => SelectedBrand is not null || SelectedType is not null;

    public string AccountActionText => IsShopMode ? "退店" : IsAuthenticated ? "退出登录" : (_appEnvironmentService.IdentityService.HasRegisteredAccountForMachine ? "登录" : "注册");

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
            var header = await ReadCustomerAsync(ct);
            if (header?.Scope.IsAuthenticated != true) return;
            var result = await _messages.GetUnreadMessageCountAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (!_sharedCustomers) await ReadCustomerAsync(ct);
            _customers.TrySetUnreadCount(header.Scope, result.Count);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException) { }
        finally { _refreshingNotifications = false; }
    }

    public string NotificationBadgeText => eShop.Messages.MessageBadgeDisplay.Text(NotificationCount);

    private static string FormatBadgeCount(int count) => count > 99 ? "..." : count.ToString();

    public IReadOnlyList<CatalogItem> Products => _products;

    public IList<string> ProductNames => _productNames;

    public IList<string> SearchFields => _searchFields;

    public string BrandFilterTitle => $"品牌（{Brands.Count}）";

    public string TypeFilterTitle => $"类别（{Types.Count}）";

    [RelayCommand]
    private void SelectSearchField(string field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return;
        }

        SelectedSearchField = field;
        if (ShowShopResults && field != "店铺")
        {
            ShowShopResults = false;
            _ = LoadFirstPageAsync();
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
        if (_requestedShopId is {} shop)
            _browsingShopId = _requestedProductId.HasValue ||
                query.TryGetValue("browseShop", out var browse) && bool.TryParse(Convert.ToString(browse), out var enabled) && enabled
                ? shop : null;
    }

    private void OnShopChanged(object? sender, EventArgs args)
    {
        if (Application.Current?.Dispatcher is { IsDispatchRequired: true } dispatcher)
            dispatcher.Dispatch(ApplyShopChanged);
        else
            ApplyShopChanged();
    }

    private void ApplyShopChanged()
    {
        _startupHeaderLoaded = false;
        ++_storefrontRequest;
        _storefront = null;
        IsShopIntroductionExpanded = false;
        ShopName = _shopContext?.CurrentShop?.Name ?? "";
        ShopStatus = _shopContext?.CurrentShop is { IsOpen: false } shop
            ? shop.BusinessHoursMessage ?? "本店休息中，仍可下单，营业后处理。" : "";
        OnPropertyChanged(nameof(IsShopMode));
        OnPropertyChanged(nameof(CanOpenPos));
        OnPropertyChanged(nameof(IsCashierMode));
        OnPropertyChanged(nameof(IsPlatformMode));
        OnPropertyChanged(nameof(AccountActionText));
        OnPropertyChanged(nameof(ShopCover));
        NotifyStorefront();
        ClearShopProducts();
        if (!_selectingLinkedShop) _shopReload = ReloadScopeAsync(null);
    }

    partial void OnShopStatusChanged(string value) => OnPropertyChanged(nameof(EmptyCatalogText));

    private void ClearShopProducts()
    {
        ++_pageRequest;
        _shopSearchRequest++;
        ShowShopResults = false;
        ShopResults.Clear();
        ShopSearchMessage = "";
        _isLoadingPage = false;
        _publishedShopId = null;
        _mallAfterShop = null;
        _mallAfterProduct = null;
        FilterGroups.Clear();
        _types.Clear();
        _brands.Clear();
        _resettingScope = true;
        BarcodeText = "";
        SelectedSearchField = "商品";
        SelectedBrand = null;
        SelectedType = null;
        _resettingScope = false;
        ResetRouteFocus();
        BadgeCount = 0;
        SelectedProduct = null;
        _products.Clear();
        _searchableProducts = [];
        _searchReturnedNoResults = false;
        _catalogLoaded = false;
        _pageIndex = 0;
        HasMoreItems = false;
        RefreshProductNames();
        CatalogScopeRevision++;
        OnPropertyChanged(nameof(EmptyCatalogText));
        OnPropertyChanged(nameof(Products));
    }

    [RelayCommand]
    private async Task ReturnToPlatformAsync()
    {
        _browsingShopId = null;
        _requestedShopId = null;
        _requestedProductId = null;
        _shopContext?.ClearShop();
        await _shopReload;
    }

    private async Task ReloadScopeAsync(int? productId)
    {
        var currentShop = _shopContext?.CurrentShopId;
        try
        {
            await Task.WhenAll(LoadFirstPageAsync(), RefreshBasketCountAsync(), RefreshStorefrontAsync(), LoadCatalogFiltersAsync(CatalogScopeRevision,CancellationToken.None));
            if (currentShop != _shopContext?.CurrentShopId) return;
            if (currentShop is null)
            {
                _catalogLoaded = true;
                return;
            }
            if (productId is int target) await FocusShopProductAsync(currentShop.Value, target);
        }
        catch (Exception error)
        {
            if (currentShop == _shopContext?.CurrentShopId) ShopStatus = "暂时无法加载商品，请重试。";
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    public override async Task InitializeAsync()
    {
        if (_requestedShopId is int requestedShop && _shopContext is not null)
        {
            _requestedShopId = null;
            var productId = _requestedProductId;
            _requestedProductId = null;
            _selectingLinkedShop = true;
            try
            {
                await _shopContext.SetShopAsync(requestedShop);
            }
            catch (Exception ex)
            {
                _shopContext.ClearShop();
                _feedbackService.Publish(FeedbackLevel.Error, "店铺暂不可访问", "店铺可能已停用，请返回平台目录。");
                System.Diagnostics.Debug.WriteLine(ex);
            }
            finally { _selectingLinkedShop = false; }

            if (_shopContext.CurrentShopId == requestedShop)
            {
                ClearShopProducts();
                await ReloadScopeAsync(productId);
                return;
            }
        }
        await _shopReload;
        if (_shopContext?.CurrentShopId is int shopId)
        {
            if (_publishedShopId != shopId && !_isLoadingPage) await ReloadScopeAsync(null);
            else await RefreshStorefrontAsync();
            return;
        }
        System.Diagnostics.Debug.WriteLine($"[CatalogRetry] InitializeAsync entered initialized={_initialized} loaded={_catalogLoaded}");
        if (_initialized && _catalogLoaded && _supplementalLoaded)
        {
            return;
        }

        var scope = CatalogScopeRevision;
        _initialized = true;
        if (!_catalogLoaded)
            _feedbackService.SetConnectionState(true);
        System.Diagnostics.Debug.WriteLine("[CatalogRetry] Loading missing catalog data");
        async Task LoadMissingCatalogDataAsync()
        {
              try
              {
                // Get Catalog, Brands and Types
                var products = _catalogLoaded
                    ? _products.ToArray()
                    : await LoadFirstPageAsync();
                System.Diagnostics.Debug.WriteLine($"[CatalogRetry] Catalog request completed products={products.Length}");
                if (scope != CatalogScopeRevision) { _feedbackService.SetConnectionState(false); return; }
                // Product data is the primary Catalog payload. Optional filter
                // or header services must not make a usable catalog look offline.
                _catalogLoaded = true;
                if (!await LoadCatalogFiltersAsync(scope, CancellationToken.None))
                {
                    _feedbackService.SetConnectionState(false);
                    return;
                }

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
        }

        if (_catalogLoaded)
            await LoadMissingCatalogDataAsync();
        else
            await IsBusyFor(LoadMissingCatalogDataAsync);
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

    public async Task RefreshHeaderAsync(bool forceSessionRefresh = true, bool showConnection = true,
        CancellationToken cancellationToken = default)
    {
        await _headerRefreshLock.WaitAsync(cancellationToken);
        var showsConnection = showConnection && _catalogLoaded;
        if (showsConnection)
            _feedbackService.SetConnectionState(true);
        try
        {
            var identity = _appEnvironmentService.IdentityService;
            try
            {
                if (forceSessionRefresh)
                    await identity.RefreshSessionAsync().WaitAsync(cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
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

            var header = await ReadCustomerAsync(cancellationToken);
            if (header is null || !_customers.IsCurrent(header.Scope)) return;
            ApplyCustomer();
            var shell = Shell.Current as AppShell;
            shell?.ApplySession(header.Scope.IsAuthenticated, header.Roles);
            _shopStaffOnly = false;
            if (IsAuthenticated && ManagementNavigationPolicy.GetTab(header.Roles) == ManagementTab.None && _shopRegistration is not null)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var staff = await _shopRegistration.GetOperationsDirectoryAsync(timeout.Token);
                    if (!_customers.IsCurrent(header.Scope)) return;
                    _shopStaffOnly = staff.Count > 0;
                    if (shell is not null) ApplyCachedStaffRole(shell);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    System.Diagnostics.Debug.WriteLine($"[Catalog] Shop staff lookup failed: {ex.GetType().Name}.");
                }
            }

            // 游客令牌也会存在，但不能让顶部按钮显示为“退出登录”。
            if (!_customers.IsCurrent(header.Scope)) return;
            OnPropertyChanged(nameof(AccountActionText));
            (Shell.Current as AppShell)?.SetAuthenticationState(IsAuthenticated);

            await RefreshBasketCountAsync(cancellationToken);
            if (_customers.IsCurrent(header.Scope))
                _startupHeaderLoaded = true;
        }
        finally
        {
            if (showsConnection) _feedbackService.SetConnectionState(false);
            _headerRefreshLock.Release();
        }
        await RefreshNotificationCountAsync(cancellationToken).WaitAsync(cancellationToken);
    }

    internal void ApplyCachedStaffRole(AppShell shell)
    {
        if (IsAuthenticated && shell.IsAuthenticated && !shell.IsPlatformAdmin && !shell.IsShopAdmin && _shopStaffOnly)
            shell.SetShopAdmin(true, staffOnly: true);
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

    private async Task RefreshBasketCountAsync(CancellationToken cancellationToken = default)
    {
        var scope = _customers.Current.Scope;
        var shopId = _shopContext?.CurrentShopId;
        if(!scope.IsAuthenticated){_customers.TrySetBasketCount(scope,shopId,0);return;}
        try
        {
            if(_storeCommerce is not null)
            {
                await new Services.Basket.CustomerCartReader(_storeCommerce,_customers).ReadAsync(cancellationToken,shopId);
                return;
            }
            var count = shopId is int id
                ? (_storeCommerce is null ? 0 : (await _storeCommerce.GetStoreCartAsync(id, CancellationToken.None)).Items.Sum(item => item.Quantity))
                : (await _appEnvironmentService.BasketService.GetBasketAsync().WaitAsync(cancellationToken))?.ItemCount ?? 0;
            _customers.TrySetBasketCount(scope, shopId, count);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"[Catalog] Unable to refresh basket count: {error}");
            if (_storeCommerce is null) _customers.TrySetBasketCount(scope, shopId, 0);
        }
    }

    [RelayCommand]
    private async Task ViewCatalogItemAsync(CatalogItem catalogItem)
    {
        SelectedProduct = null;

        if (catalogItem is null)
        {
            return;
        }

        if (catalogItem.ShopId > 0 && _shopContext is not null)
        {
            await _shopContext.SetShopAsync(catalogItem.ShopId);
        }
        if (_shopContext?.CurrentShopId is int shopId)
        {
            if (catalogItem.ShopId == shopId)
            {
                if (catalogItem.Bundle is not null)
                {
                    await NavigationService.NavigateToAsync("StoreCheckout", new Dictionary<string, object> { ["shopId"] = shopId });
                    return;
                }
                await NavigationService.NavigateToAsync("ShopWorkspace", new Dictionary<string, object>
                { ["shopId"] = shopId, ["productId"] = catalogItem.Id });
            }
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
        ResetRouteFocus();
        if (await TrySearchShopsAsync()) return;
        ShowShopResults = false;
        await LoadFirstPageAsync();
    }

    private bool IsShopScopeSearch =>
        IsPlatformMode && SelectedSearchField == "店铺" && !string.IsNullOrWhiteSpace(BarcodeText);

    private async Task<bool> TrySearchShopsAsync()
    {
        if (!IsShopScopeSearch) return false;
        var request = ++_shopSearchRequest;
        var term = BarcodeText.Trim();
        await IsBusyFor(async () =>
        {
            try
            {
                var shops = _shopDirectory is null
                    ? new List<ShopDirectoryEntry>()
                    : await _shopDirectory.SearchStoreDirectoryAsync(term, CancellationToken.None);
                if (request != _shopSearchRequest) return;
                ShopResults.Clear();
                foreach (var shop in shops.OrderByDescending(shop => shop.IsOpen).ThenBy(shop => shop.Name))
                {
                    ShopResults.Add(shop);
                }

                ShopSearchMessage = ShopResults.Count == 0 ? "没有找到匹配的店铺。" : "";
                ShowShopResults = true;
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
            {
                if (request != _shopSearchRequest) return;
                System.Diagnostics.Debug.WriteLine(error);
                ShopResults.Clear();
                ShopSearchMessage = "店铺搜索失败，请稍后重试。";
                ShowShopResults = true;
            }
        });
        return true;
    }

    [RelayCommand]
    private async Task OpenShopResultAsync(ShopDirectoryEntry shop)
    {
        if (shop is null || _shopContext is null) return;
        try
        {
            await _shopContext.SetShopAsync(shop.Id);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine(error);
            _feedbackService.Publish(FeedbackLevel.Error, "店铺暂不可访问", "店铺可能已停用，请稍后再试。");
        }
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
        ResetRouteFocus();
        _ = LoadFirstPageAsync();
        _searchReturnedNoResults = false;
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!HasMoreItems || _isLoadingPage || IsBusy) return;
        await LoadPageAsync(_pageIndex + 1, false);
    }

    internal async Task<bool> PreloadStartupAsync(CancellationToken cancellationToken)
    {
        if (!await PreloadFirstPageAsync(cancellationToken)) return false;

        var scope = CatalogScopeRevision;
        var filters = LoadCatalogFiltersAsync(scope, cancellationToken);
        var header = RefreshHeaderAsync(forceSessionRefresh: false, showConnection: false,
            cancellationToken: cancellationToken);
        await Task.WhenAll(filters, header);
        cancellationToken.ThrowIfCancellationRequested();

        _supplementalLoaded = scope == CatalogScopeRevision && await filters;
        _initialized = _supplementalLoaded;
        return _supplementalLoaded;
    }

    private async Task<bool> LoadCatalogFiltersAsync(long scope, CancellationToken cancellationToken)
    {
        var environment = _customers.Current.Scope.Environment;
        if (_shopContext?.CurrentShopId is int shop)
        {
            var navigation=_shopDirectory is null?new ShopPublicNavigation([],[]):await _shopDirectory.GetPublicShopNavigationAsync(shop,cancellationToken);
            if (shop!=_shopContext?.CurrentShopId||scope!=CatalogScopeRevision||environment!=_customers.Current.Scope.Environment)return false;
            FilterGroups.Clear();
            _types.ReloadData(navigation.Categories.Select((name,index)=>new CatalogTypeSelectionViewModel{Value=new CatalogType{Id=index+1,Type=name}}));
            _brands.ReloadData(navigation.Brands.Select((name,index)=>new CatalogBrandSelectionViewModel{Value=new CatalogBrand{Id=index+1,Brand=name}}));
            OnPropertyChanged(nameof(BrandFilterTitle));OnPropertyChanged(nameof(TypeFilterTitle));return true;
        }
        var service = _appEnvironmentService.CatalogService;
        var brandsTask = service.GetCatalogBrandAsync();
        var typesTask = service.GetCatalogTypeAsync();
        var groupsTask = _shopService is null
            ? Task.FromResult<IReadOnlyList<FilterGroupConfiguration>>(Array.Empty<FilterGroupConfiguration>())
            : _shopService.GetFilterConfigurationAsync(cancellationToken);

        await Task.WhenAll(brandsTask, typesTask, groupsTask).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (environment != _customers.Current.Scope.Environment || scope != CatalogScopeRevision) return false;

        FilterGroups.Clear();
        foreach (var group in await groupsTask ?? Array.Empty<FilterGroupConfiguration>())
            FilterGroups.Add(group);
        _brands.ReloadData((await brandsTask).Select(brand => new CatalogBrandSelectionViewModel { Value = brand }));
        _types.ReloadData((await typesTask).OrderBy(type => type.DisplayOrder).ThenBy(type => type.Type)
            .Select(type => new CatalogTypeSelectionViewModel { Value = type }));
        OnPropertyChanged(nameof(BrandFilterTitle));
        OnPropertyChanged(nameof(TypeFilterTitle));
        return true;
    }

    internal async Task<bool> PreloadFirstPageAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_catalogLoaded) return true;

        var scope = CatalogScopeRevision;
        await LoadFirstPageAsync(cancellationToken);
        if (scope != CatalogScopeRevision) return false;

        _catalogLoaded = true;
        return true;
    }

    private async Task<CatalogItem[]> LoadFirstPageAsync(CancellationToken cancellationToken = default)
    {
        var shopId = _shopContext?.CurrentShopId;
        var environment = _customers.Current.Scope.Environment;
        var expectedRequest = _pageRequest + 1;
        await LoadPageAsync(0, true, cancellationToken);
        if (shopId is not null || _shopContext?.CurrentShopId is not null || _shopDirectory is not null) return _products.ToArray();

        // Keep the existing public catalog endpoint as a fallback for guests. This
        // handles deployments where the new paginated route is unavailable or
        // returns an empty page while the public catalog route still has data.
        if (_products.Count == 0 && string.IsNullOrWhiteSpace(BarcodeText) && SelectedBrand is null && SelectedType is null)
        {
            var products = (await _appEnvironmentService.CatalogService.GetCatalogAsync()
                .WaitAsync(cancellationToken)).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            if (environment != _customers.Current.Scope.Environment || _shopContext?.CurrentShopId is not null || expectedRequest != _pageRequest)
                return _products.ToArray();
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

    private async Task LoadPageAsync(int pageIndex, bool replace, CancellationToken cancellationToken = default)
    {
        var shopId = _shopContext?.CurrentShopId;
        if (_isLoadingPage && (!replace || shopId is null)) return;
        var environment = _customers.Current.Scope.Environment;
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
            var requestTask = shopId is int id
                ? LoadShopPageAsync(id, pageIndex, search)
                : _shopDirectory is not null ? LoadPublicMallPageAsync(pageIndex, search, request, cancellationToken)
                : _appEnvironmentService.CatalogService.GetCatalogPageAsync(
                    search, searchField, SelectedBrand?.Id, SelectedType?.Id, pageIndex, PageSize);
            var page = await requestTask.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (environment != _customers.Current.Scope.Environment || request != _pageRequest || shopId != _shopContext?.CurrentShopId) return;
            var data = page.Data ?? new List<CatalogItem>();
            if (replace) _products.ReloadData(data);
            else foreach (var item in data)
                if (shopId is null || !_products.Any(existing => existing.Id == item.Id && existing.Bundle?.Id == item.Bundle?.Id)) _products.Add(item);
            _publishedShopId = shopId;
            _pageIndex = page.PageIndex;
            _totalItems = page.Count;
            var pagedItems = data.Count(item => item.Bundle is null);
            HasMoreItems = page.HasMore ?? ((pageIndex * (long)Math.Max(1, page.PageSize) + pagedItems) < _totalItems && pagedItems > 0);
            _searchableProducts = _products.ToArray();
            RefreshProductNames();
            // Keep the binding valid even when a platform CollectionView does not
            // observe the Reset notification from ObservableCollectionEx.
            OnPropertyChanged(nameof(Products));
            _searchReturnedNoResults = replace && data.Count == 0;
        }
        finally { if (request == _pageRequest) _isLoadingPage = false; }
    }

    private async Task<CatalogRoot> LoadPublicMallPageAsync(int pageIndex, string? search, long request, CancellationToken ct)
    {
        var directory = _shopDirectory ?? throw new InvalidOperationException("店铺目录服务未配置。");
        var afterShop = pageIndex == 0 ? null : _mallAfterShop;
        var afterProduct = pageIndex == 0 ? null : _mallAfterProduct;
        PublicMallPage page;
        do
        {
            page = await directory.GetPublicMallProductsAsync(afterShop, afterProduct, search, SelectedType?.Type, ct);
            if (request != _pageRequest) throw new OperationCanceledException();
            if (page.NextShopId == afterShop && page.NextProductId == afterProduct && page.NextShopId.HasValue)
                throw new InvalidOperationException("商城分页未前进，请重试。");
            afterShop = page.NextShopId;
            afterProduct = page.NextProductId;
        } while (page.Items.Length == 0 && afterShop.HasValue);
        _mallAfterShop = afterShop;
        _mallAfterProduct = afterProduct;
        var items = page.Items.Where(row => row.ShopId > 0 && row.ProductId > 0).Select(row => new CatalogItem
        {
            Id = row.ProductId, ShopId = row.ShopId, Name = row.Name, Price = row.Price,
            PublicDisplay = row.Display, IsPublicMallSummary = true,
            PictureUri = row.HasImage ? _shopRegistration?.StorefrontProductImageUrl(row.ShopId, row.ProductId, null) ?? "noimage.png" : "noimage.png"
        }).ToList();
        return new CatalogRoot { PageIndex = pageIndex, PageSize = 24, Count = items.Count, Data = items, HasMore = afterShop.HasValue };
    }

    private async Task<CatalogRoot> LoadShopPageAsync(int shopId, int pageIndex, string? search, int? productId = null)
    {
        var directory = _shopDirectory ?? throw new InvalidOperationException("店铺目录服务未配置。");
        var page = await directory.GetStoreProductsAsync(shopId, false, pageIndex, search, CancellationToken.None,
            null, productId is null ? SelectedType?.Type : null,
            productId is null ? SelectedBrand?.Brand : null, null, productId);
        var data = page.Data.Where(product => product.Published).Select(product => new CatalogItem
        {
            Id = product.Id, ProductKey = product.ProductKey, ShopId = shopId, Name = product.Name,
            Description = product.Description, Price = product.Price, Variants = product.Variants,
            AvailableStock = product.AvailableStock,PictureUri=_shopRegistration?.StorefrontProductImageUrl(shopId,product.Id,null)??"noimage.png",
            CatalogTypeId = product.CatalogTypeId, CatalogBrandId = product.CatalogBrandId, Tags = product.Tags
        }).ToList();
        // Bundles have their own identity and are not part of the server's product pagination.
        // Product-only category/brand filters must not be presented as matching bundle metadata.
        if (pageIndex == 0 && productId is null && SelectedType is null && SelectedBrand is null && _storeCommerce is not null)
        {
            var bundles = await _storeCommerce.GetStoreBundleOptionsAsync(shopId, CancellationToken.None);
            data.AddRange(bundles.Where(bundle => bundle.CanPurchase && bundle.Components.Length > 0 &&
                (string.IsNullOrWhiteSpace(search) || bundle.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
                .Select(bundle => new CatalogItem
                {
                    Id = 0, ShopId = shopId, Name = bundle.Name, Description = bundle.Contents,
                    Price = bundle.TotalPrice, AvailableStock = bundle.AvailableStock, Bundle = bundle,PictureUri=_shopRegistration?.StorefrontProductImageUrl(shopId,bundle.Components[0].ProductId,null)??"noimage.png"
                }));
        }
        return new CatalogRoot
        {
            PageIndex = page.PageIndex, PageSize = page.PageSize, Count = (int)Math.Min(int.MaxValue, page.Count),
            Data = data
        };
    }

    private void ResetRouteFocus()
    {
        ++_focusRevision;
        if (FocusedProduct is { } focused) focused.IsRouteFocused = false;
        FocusedProduct = null;
        FocusMessage = "";
    }

    private async Task FocusShopProductAsync(int shopId, int productId)
    {
        var request = _focusRevision;
        var item = _products.FirstOrDefault(product => product.Id == productId);
        if (item is null)
        {
            var page = await LoadShopPageAsync(shopId, 0, null, productId);
            if (request != _focusRevision || shopId != _shopContext?.CurrentShopId) return;
            item = _products.FirstOrDefault(product => product.Id == productId);
            if (item is not null) { SetRouteFocus(item); return; }
            item = page.Data.FirstOrDefault(product => product.Id == productId);
            if (item is not null)
            {
                _products.Insert(0, item);
                _searchableProducts = _products.ToArray();
                RefreshProductNames();
                OnPropertyChanged(nameof(Products));
            }
        }
        if (item is null)
        {
            FocusMessage = "商品可能已下架。";
            return;
        }

        SetRouteFocus(item);
    }

    private void SetRouteFocus(CatalogItem item)
    {
        item.IsRouteFocused = true;
        FocusedProduct = item;
#if ANDROID && DEBUG
        Android.Util.Log.Info("eShop.ShopEntry",$"Focused shop={_shopContext?.CurrentShopId} product={item.Id} name={item.Name}");
#endif
    }

    internal async Task ExpireFocusAsync(CatalogItem item)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(2500));
        if (!ReferenceEquals(FocusedProduct, item)) return;
        item.IsRouteFocused = false;
        FocusedProduct = null;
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
                ShowShopResults = false;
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
                ShowShopResults = false;
                SelectCatalogBrand(default);
                SelectCatalogType(default);
                await LoadFirstPageAsync();
                IsFiltering = false;
            });
    }

    [RelayCommand]
    private async Task ViewBasket()
    {
        await Services.Basket.CustomerCartNavigation.OpenAsync(NavigationService);
    }

    [RelayCommand]
    private Task ViewNotificationsAsync()
    {
#if WINDOWS
        return Views.MessagePreviewPage.ShowAsync();
#else
        return NavigationService.NavigateToAsync("Notifications");
#endif
    }

    [RelayCommand]
    private async Task SwitchAccountAsync()
    {
        if (IsShopMode) { await ReturnToPlatformAsync(); await NavigationService.NavigateToAsync("//Main/Catalog"); return; }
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
