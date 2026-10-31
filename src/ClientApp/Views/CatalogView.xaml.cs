using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.Views;

public partial class CatalogView
{
    private bool _openingScanner;
    private readonly CatalogViewModel _viewModel;
    private DateTimeOffset _lastHeaderRefresh = DateTimeOffset.MinValue;

    public CatalogView(CatalogViewModel viewModel)
    {
        NavigationPage.SetBackButtonTitle(this, string.Empty);
        BindingContext = _viewModel = viewModel;

        InitializeComponent();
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

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            await _viewModel.InitializeAsyncCommand.ExecuteAsync(null);
            var hasDynamicFilters = _viewModel.FilterGroups.Count > 0;
            DynamicFilterView.IsVisible = hasDynamicFilters;
            LegacyFilterGrid.IsVisible = !hasDynamicFilters;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to initialize {GetType().Name}: {ex}");
        }

        _viewModel.RestoreCatalogAfterNoResults();
        if (DateTimeOffset.UtcNow - _lastHeaderRefresh > TimeSpan.FromSeconds(30))
        {
            _lastHeaderRefresh = DateTimeOffset.UtcNow;
            _ = _viewModel.RefreshHeaderAsync();
        }

        WeakReferenceMessenger.Default
            .Register<CatalogView, ProductCountChangedMessage>(
                this,
                async (recipient, message) =>
                {
                    await recipient.Dispatcher.DispatchAsync(
                        async () =>
                        {
                            await recipient.badge.ScaleToAsync(1.2);
                            await recipient.badge.ScaleToAsync(1.0);
                        });
                });
        WeakReferenceMessenger.Default.Register<CatalogView, UserProfileUpdatedMessage>(this, (recipient, message) =>
        {
            recipient._lastHeaderRefresh = DateTimeOffset.MinValue;
            _ = recipient._viewModel.RefreshHeaderAsync();
        });

        WeakReferenceMessenger.Default
            .Register<CatalogView, NotificationCountChangedMessage>(
                this,
                async (recipient, message) =>
                {
                    await recipient.Dispatcher.DispatchAsync(
                        async () =>
                        {
                            await recipient.notificationBadge.ScaleToAsync(1.2);
                            await recipient.notificationBadge.ScaleToAsync(1.0);
                        });
                });
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();

        Scanner.Close();
        WeakReferenceMessenger.Default.Unregister<ProductCountChangedMessage>(this);
        WeakReferenceMessenger.Default.Unregister<NotificationCountChangedMessage>(this);
        WeakReferenceMessenger.Default.Unregister<UserProfileUpdatedMessage>(this);
    }

}
