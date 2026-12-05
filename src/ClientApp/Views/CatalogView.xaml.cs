using System.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.Views;

public partial class CatalogView
{
    private async void OpenLocalListings(object sender, EventArgs args)
    {
        if (_viewModel.IsShopMode || Handler?.MauiContext?.Services is not { } services) return;
        var shops = services.GetRequiredService<Services.Shops.ShopRegistrationService>();
        var customers = services.GetRequiredService<Services.Identity.CustomerContext>();
        var scope = customers.Current.Scope;
        await Navigation.PushAsync(new LocalListingsPage(shops, customers, scope,
            contact => Navigation.PushModalAsync(new PrivateContactPage(shops, customers, scope, contact))));
    }

    private async Task RefreshLocalListingsLinkAsync(int appearance)
    {
        LocalListingsLink.IsVisible = false;
        if (_viewModel.IsShopMode || Handler?.MauiContext?.Services is not { } services) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            var available = await services.GetRequiredService<Services.Shops.ShopRegistrationService>()
                .LocalListingsAvailableAsync(timeout.Token);
            if (appearance == _catalogAppearance && _catalogVisible && !_viewModel.IsShopMode)
                LocalListingsLink.IsVisible = available;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { }
    }

    private async void OpenStorefrontEditor(object sender, EventArgs args)
    {
        if (!_viewModel.CanEditStorefront || _viewModel.StorefrontShop is not { } shop ||
            Handler?.MauiContext?.Services is not { } services) return;
        var service = services.GetRequiredService<Services.Shops.ShopRegistrationService>();
        var images = services.GetRequiredService<Services.Images.IImagePreparationService>();
        await Navigation.PushAsync(new ShopStorefrontEditor(shop.Id, shop.Name, service, images));
    }

    private async void OpenFeaturedProduct(object sender, TappedEventArgs args)
    {
        PauseFeaturedForInteraction();
        if (args.Parameter is Services.Shops.StorefrontProduct product)
            await _viewModel.OpenFeaturedCommand.ExecuteAsync(product);
    }

    private bool _openingScanner;
    private bool _catalogVisible;
    private int _catalogAppearance;
    private Microsoft.Maui.Dispatching.IDispatcherTimer _promotionTimer;
    private readonly CatalogViewModel _viewModel;
    private CancellationTokenSource _messagePolling;
    private async Task PollMessagesAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _viewModel.RefreshNotificationCountAsync(ct);
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public CatalogView(CatalogViewModel viewModel)
    {
        NavigationPage.SetBackButtonTitle(this, string.Empty);
        BindingContext = _viewModel = viewModel;
        WeakReferenceMessenger.Default.Register<CatalogView, UserProfileUpdatedMessage>(this, (recipient, message) =>
        {
            if (message.CatalogAlreadyRefreshed && recipient._viewModel.HasStartupHeader) return;
            _ = recipient.Dispatcher.DispatchAsync(() =>
                recipient._viewModel.RefreshHeaderAsync(showConnection: DeviceInfo.Platform != DevicePlatform.Android));
        });

        InitializeComponent();
        ConfigureWindowsShopCatalog();
        Loaded += (_, _) => AttachCatalogTab();
        Scanner.BarcodeDetected += value => viewModel.BarcodeText = value;
        Scanner.CameraError += async ex =>
        {
            System.Diagnostics.Debug.WriteLine($"Unable to scan barcode: {ex}");
            await DisplayAlertAsync("扫码失败", "无法读取相机或所选图片，请重试。", "确定");
        };
        Scanner.ImageBarcodeNotFound += async () =>
            await DisplayAlertAsync("未识别到条码", "所选图片中没有识别到条形码或二维码。", "确定");
    }

    private async void ToggleSearchScope(object sender, TappedEventArgs e)
    {
        if (SearchScopePopup.IsVisible)
        {
            await CloseSearchScopeAsync();
            return;
        }

        SearchScopePopup.IsVisible = true;
        SearchScopePopup.Opacity = 0;
        _ = SearchScopeArrow.RotateToAsync(90, 150);
        await SearchScopePopup.FadeToAsync(1, 150);
    }

    private async void SearchScopeOptionClicked(object sender, EventArgs e)
    {
        await CloseSearchScopeAsync();
    }

    private async Task CloseSearchScopeAsync()
    {
        await SearchScopePopup.FadeToAsync(0, 120);
        SearchScopePopup.IsVisible = false;
        await SearchScopeArrow.RotateToAsync(0, 120);
    }

    private void BrandCheckChanged(object sender, CheckedChangedEventArgs e)
    {
        if (sender is CheckBox { BindingContext: CatalogBrandSelectionViewModel selection })
        {
            _viewModel.SetBrandSelection(selection, e.Value);
        }
    }

    private void TypeCheckChanged(object sender, CheckedChangedEventArgs e)
    {
        if (sender is CheckBox { BindingContext: CatalogTypeSelectionViewModel selection })
        {
            _viewModel.SetTypeSelection(selection, e.Value);
        }
    }

    private async void ScanBarcode_Clicked(object sender, EventArgs e)
    {
        if (_openingScanner)
        {
            return;
        }

        _openingScanner = true;
        try
        {
            // Request permission while staying on the current Shell content.
            var granted = await BarcodeScanning.Methods.AskForRequiredPermissionAsync();
            if (!granted)
            {
                await DisplayAlertAsync("需要相机权限", "请在系统设置中允许使用相机后重试，也可以手动输入。", "确定");
                return;
            }

            if (Window is null || Shell.Current?.CurrentPage != this)
            {
                return;
            }

            Scanner.Open();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to open barcode scanner: {ex}");
            await DisplayAlertAsync("扫码", "无法打开扫码相机，请检查相机是否可用。", "确定");
        }
        finally
        {
            _openingScanner = false;
        }
    }

    // This page initializes below after refreshing its header. Running the base
    // initializer as well can consume a first navigation before Shell applies
    // the one-shot shop selection, leaving the platform catalog on screen.
    protected override bool InitializeViewModelOnAppearing => false;
    protected override bool RefreshCurrencyOnAppearing =>
        DeviceInfo.Platform != DevicePlatform.Android || !_viewModel.CanUsePlatformCatalogSnapshot;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var appearance = ++_catalogAppearance;
        _catalogVisible = true;
        _ = RefreshLocalListingsLinkAsync(appearance);
        RefreshWindowsShopCatalog(null);
        _viewModel.PropertyChanged -= OnCatalogChanged;
        _viewModel.PropertyChanged += OnCatalogChanged;
        SchedulePromotionRefresh();
        StartFeaturedRotation();
        AttachCatalogTab();
        var isAndroid = DeviceInfo.Platform == DevicePlatform.Android;
        _messagePolling?.Cancel();
        _messagePolling = isAndroid ? null : new CancellationTokenSource();
        try
        {
            if (!isAndroid || !_viewModel.HasStartupHeader)
                await _viewModel.RefreshHeaderAsync(showConnection: !isAndroid);
            if (_messagePolling is { } polling) _ = PollMessagesAsync(polling.Token);
            if (!isAndroid)
                await _viewModel.InitializeAsyncCommand.ExecuteAsync(null);
            else if (!_viewModel.CanUsePlatformCatalogSnapshot)
                await _viewModel.InitializeAsync();
            else
                System.Diagnostics.Debug.WriteLine("[Catalog] Displaying the startup snapshot.");
            if (!_catalogVisible) return;
            var hasDynamicFilters = _viewModel.FilterGroups.Count > 0;
            DynamicFilterView.IsVisible = hasDynamicFilters;
            LegacyFilterGrid.IsVisible = !hasDynamicFilters;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to initialize {GetType().Name}: {ex}");
        }

        if (!_catalogVisible || appearance != _catalogAppearance) return;
        _viewModel.RestoreCatalogAfterNoResults();
        WeakReferenceMessenger.Default.Unregister<ProductCountChangedMessage>(this);
        WeakReferenceMessenger.Default.Unregister<NotificationCountChangedMessage>(this);
        WeakReferenceMessenger.Default
            .Register<CatalogView, ProductCountChangedMessage>(
                this,
                async (recipient, message) =>
                {
                    await recipient.Dispatcher.DispatchAsync(
                        async () =>
                        {
                            await recipient.CustomerHeader.AnimateBasketAsync();
                        });
                });

        WeakReferenceMessenger.Default
            .Register<CatalogView, NotificationCountChangedMessage>(
                this,
                async (recipient, message) =>
                {
                    await recipient.Dispatcher.DispatchAsync(
                        async () =>
                        {
                            await recipient.CustomerHeader.AnimateNotificationsAsync();
                        });
                });
    }

    protected override void OnDisappearing()
    {
        ++_catalogAppearance;
        _catalogVisible = false;
        _promotionTimer?.Stop();
        _featuredTimer?.Stop();
        _viewModel.PropertyChanged -= OnCatalogChanged;
        DetachCatalogTab();
        base.OnDisappearing();
        _messagePolling?.Cancel();
        _messagePolling?.Dispose();
        _messagePolling = null;

        Scanner.Close();
        WeakReferenceMessenger.Default.Unregister<ProductCountChangedMessage>(this);
        WeakReferenceMessenger.Default.Unregister<NotificationCountChangedMessage>(this);
    }

    internal bool ReturnToPlatform()
    {
        if (!_viewModel.IsShopMode) return false;
        _ = _viewModel.ReturnToPlatformCommand.ExecuteAsync(null);
        return true;
    }

    protected override bool OnBackButtonPressed() => ReturnToPlatform() || base.OnBackButtonPressed();

    private void OnCatalogChanged(object sender, PropertyChangedEventArgs args)
    {
        RefreshWindowsShopCatalog(args.PropertyName);
        if (args.PropertyName is nameof(CatalogViewModel.ShopIntroduction) or nameof(CatalogViewModel.IsShopIntroductionExpanded))
            Dispatcher.Dispatch(UpdateIntroductionToggle);
        if (args.PropertyName == nameof(CatalogViewModel.FeaturedProducts))
        {
            FeaturedCarousel.Position = 0;
            UpdateFeaturedPosition();
        }
        if (args.PropertyName == nameof(CatalogViewModel.Products))
            _viewModel.RefreshFeaturedPictures();
        if (args.PropertyName == nameof(CatalogViewModel.Products)) SchedulePromotionRefresh();
        if (args.PropertyName == nameof(CatalogViewModel.FocusedProduct) &&
            _viewModel.FocusedProduct is CatalogItem product)
        {
            _ = Dispatcher.DispatchAsync(async () =>
            {
                if (!ReferenceEquals(_viewModel.FocusedProduct, product)) return;
                // Let the native collection measure any row just appended by the ID lookup.
                await Task.Delay(150);
                if (!ReferenceEquals(_viewModel.FocusedProduct, product)) return;
                ActiveCatalogProducts.ScrollTo(product, position: ScrollToPosition.Start, animate: false);
                await _viewModel.ExpireFocusAsync(product);
            });
        }
        else if (args.PropertyName == nameof(CatalogViewModel.Products) && Products.ItemsSource is not null &&
                 _displayedScope != _viewModel.CatalogScopeRevision && _viewModel.Products.Count > 0)
        {
            _displayedScope = _viewModel.CatalogScopeRevision;
            Dispatcher.Dispatch(() => ActiveCatalogProducts.ScrollTo(0, position: ScrollToPosition.Start, animate: false));
        }
    }

    private int _displayedScope;
    private CollectionView ActiveCatalogProducts
    {
        get
        {
#if WINDOWS
            if(_viewModel.IsShopMode&&_windowsShopProducts is not null)return _windowsShopProducts;
#endif
            return Products;
        }
    }
    partial void ConfigureWindowsShopCatalog();
    partial void RefreshWindowsShopCatalog(string? propertyName);
    partial void AttachCatalogTab();
    partial void DetachCatalogTab();
}
