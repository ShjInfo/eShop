#nullable enable

using System.ComponentModel;
using EShop.Maui.Amap;

namespace eShop.ClientApp.Views;

/// <summary>
/// MapView 的高德实现。与原 MapView.xaml.cs 保持相同类名与相同构造函数签名，
/// 因此 MauiProgram.RegisterViews() 与 AppShell 的 ContentTemplate 都无需改动。
///
/// 刻意不修改 MapViewModel：这里只做「Store → MapPin」的投影，ViewModel 继续输出
/// WGS-84 坐标，到 GCJ-02 的转换统一由 AmapMapHandler 负责。
///
/// 隐私同意时序（本类最关键的设计约束）：
/// 高德 SDK 要求在调用任何接口前完成合规声明，而 MAUI Handler 在控件加入可视树时
/// 就会创建 MapView 并调用 SDK。所以 _mapControl 只能在 TryDeclareCompliance()
/// 成功之后才 new 出来并挂到 ContentHost 上。在此之前界面上只有同意说明或拒绝提示，
/// 不存在任何高德控件，SDK 无从被触碰。
/// </summary>
public partial class MapView
{
    private readonly MapViewModel _viewModel;

    private NativeMap? _mapControl;

    private bool _isSubscribed;

    /// <summary>OnLoaded 在 Tab 切换时会多次触发，需防止重复构建界面。</summary>
    private bool _isContentLoaded;

    public MapView(MapViewModel viewModel, CatalogViewModel customerHeader)
    {
        _viewModel = viewModel;

        BindingContext = viewModel;
        viewModel.PageCreated();
        InitializeComponent();
        ConfigureCustomerHeader(customerHeader);

        // MapViewModel 是 Singleton 而本页是 Transient，订阅后不退订会让 ViewModel
        // 长期持有页面引用造成泄漏，因此 Loaded/Unloaded 成对处理。
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnAppearing()
    {
        _viewModel.SetVisible(true);
        _ = EnableNativeLocationAsync();
        _ = RefreshCustomerHeaderAsync();
        base.OnAppearing();
    }

    protected override void OnDisappearing()
    {
        _viewModel.SetVisible(false);
        if (_mapControl is not null) _mapControl.IsShowingUser = false;
        _viewModel.ClearShopCommand.Execute(null);
        base.OnDisappearing();
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (!_isSubscribed)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _isSubscribed = true;
        }

        if (_isContentLoaded)
        {
            // 地图已建好（Tab 切回），只需刷新一次数据：InitializeAsync 不会重跑，
            // Stores 仍是旧值，不补投影会导致第二次进入停在空地图上。
            ProjectStores(_viewModel.Stores);
            return;
        }

        _isContentLoaded = true;

        if (MapPrivacyConsent.HasConsented)
        {
            // 之前已同意过：仍需向 SDK 声明（声明是进程级状态，App 重启后要重新做）。
            EnsureMapReady();
        }
        else
        {
            ShowConsentView();
        }
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (!_isSubscribed)
        {
            return;
        }

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _isSubscribed = false;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if(Dispatcher.IsDispatchRequired){Dispatcher.Dispatch(()=>OnViewModelPropertyChanged(sender,e));return;}
        if (e.PropertyName == nameof(MapViewModel.Stores))
        {
            ProjectStores(_viewModel.Stores);
        }
        else if (e.PropertyName == nameof(MapViewModel.SelectedShop))
        {
            UpdateInfoWindow();
        }
        else if (e.PropertyName == nameof(MapViewModel.IsShowingUser) && _mapControl is not null)
        {
            _ = EnableNativeLocationAsync();
        }
        else if ((e.PropertyName is nameof(MapViewModel.MapCenter) or nameof(MapViewModel.RadiusMeters)) &&
                 _mapControl is not null && _viewModel.MapCenter is not null)
        {
            CenterMap(_viewModel.MapCenter);
        }
    }

    private void ShowConsentView()
    {
        ContentHost.Content = MapPrivacyConsent.BuildConsentView(
            onAccepted: () =>
            {
                MapPrivacyConsent.RecordDecision(true);

                if (EnsureMapReady())
                {
                    // 同意后立即投影一次：此时 ViewModel 的 Stores 可能早已就绪，
                    // 而 PropertyChanged 不会再触发，不补一次就会是空地图。
                    ProjectStores(_viewModel.Stores);
                }

                return Task.CompletedTask;
            },
            onDeclined: () =>
            {
                MapPrivacyConsent.RecordDecision(false);
                ShowDeclinedView();
                return Task.CompletedTask;
            });
    }

    private void ShowDeclinedView()
    {
        ContentHost.Content = MapPrivacyConsent.BuildDeclinedView(
            onRetry: () =>
            {
                ShowConsentView();
                return Task.CompletedTask;
            });
    }

    /// <summary>
    /// 完成合规声明并创建地图控件。返回 false 表示声明失败，此时不创建地图，
    /// 改为显示可读的错误提示——白屏对排查毫无帮助，明确报错才有价值。
    /// </summary>
    private bool EnsureMapReady()
    {
        if (_mapControl is not null)
        {
            return true;
        }

        if (!MapPrivacyConsent.TryDeclareCompliance())
        {
            ContentHost.Content = new Label
            {
                Text = "高德地图隐私合规声明失败，地图无法加载。\n" +
                       "通常是绑定层与 SDK 版本不匹配所致，请检查 AAR 版本。",
                FontSize = 14,
                LineHeight = 1.4,
                TextColor = Color.FromArgb("#B00020"),
                Padding = new Thickness(24),
                VerticalOptions = LayoutOptions.Center,
            };
            return false;
        }

        _mapControl = new NativeMap
        {
            IsScrollEnabled = true,
            IsZoomEnabled = true,
            IsShowingUser = false,
            ShowLocationButton = false,
        };

        _mapControl.PinClicked += OnPinClicked;
        _mapControl.CameraIdle += OnCameraIdle;
        _mapControl.UserLocationChanged += (_, location) =>
            MainThread.BeginInvokeOnMainThread(() => _viewModel.UpdateNativeLocation(location));
        _mapControl.LocationFailed += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_viewModel.CanUseNativeLocation && _viewModel.CurrentLocation is null)
                _viewModel.LocationNotice = "暂时无法获取当前位置，可移动地图选择区域。";
        });
        _mapControl.MapTapped += OnMapTapped;
        const string waiting="底图暂未定位到本小区，请重试；仍可从下方查看店铺。";
        _mapControl.RegionStatusChanged+=(_,ready)=>MainThread.BeginInvokeOnMainThread(()=>
        {
            if(!ready)_viewModel.LocationNotice=waiting;
            else if(_viewModel.LocationNotice==waiting)_viewModel.LocationNotice=null;
        });
        _mapControl.InfoWindowAction += OnInfoWindowAction;
        _mapControl.InfoWindowContact += async (_, kind) => await OpenContactAsync(kind);

        // 先设属性再挂载：此时 Handler 尚未创建，属性变更不会触发原生调用；
        // 控件进入可视树时 Handler 会一次性把所有属性映射到原生视图，避免竞态。
        ProjectStores(_viewModel.Stores);

        if (_viewModel.MapCenter is not null)
        {
            CenterMap(_viewModel.MapCenter);
        }

        ContentHost.Content = _mapControl;
        _ = EnableNativeLocationAsync();

        return true;
    }

    private async Task EnableNativeLocationAsync()
    {
        if (_mapControl is null) return;
        var granted = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
        // Do not request permission from the handler or start location while hidden.
        _mapControl.IsShowingUser = _viewModel.CanUseNativeLocation && granted == PermissionStatus.Granted;
        if (_viewModel.CanUseNativeLocation && granted != PermissionStatus.Granted)
            _viewModel.IsShowingUser = false;
    }

    private void ProjectStores(IEnumerable<Store>? stores)
    {
        // 未同意前 _mapControl 为 null，此时 ViewModel 的数据变更只需忽略，
        // 待用户同意后会由 EnsureMapReady 补一次投影。
        if (_mapControl is null)
        {
            return;
        }

        var list = stores?.ToList();
        if (list is null || list.Count == 0)
        {
            _mapControl.ShowInfoWindow(null);
            _mapControl.Pins = Array.Empty<MapPin>();
            return;
        }

        var pins = list
            .Select(s => new MapPin
            {
                // Store.Location 是 Microsoft.Maui.Devices.Sensors.Location，
                // 其 Latitude/Longitude 按约定视为 WGS-84，此处不做任何转换。
                Location = new GeoPoint(s.Location.Latitude, s.Location.Longitude),
                Label = s.Description,
                Address = s.Address,
                Tag = s,
            })
            .ToList();

        _mapControl.Pins = pins;
        UpdateInfoWindow();
    }

    private void CenterMap(Location location)
    {
#if ANDROID && DEBUG
        global::Android.Util.Log.Info("eShop.MapRegion",$"Request center={location.Latitude:R},{location.Longitude:R} handler={_mapControl?.Handler is not null}");
#endif
        var span = eShop.Nearby.NearbyRadius.Span(location.Latitude, _viewModel.RadiusMeters);
        _mapControl!.Region = new MapRegion(new GeoPoint(location.Latitude, location.Longitude),
            span.Latitude, span.Longitude);
    }

    private void OnCameraIdle(object? sender, Location center) =>
        _ = _viewModel.CameraIdleAsync(center.Latitude, center.Longitude);

    private void OnMapTapped(object? sender, EventArgs e) => _viewModel.ClearShopCommand.Execute(null);

    private void UpdateInfoWindow()
    {
        if (_mapControl is not { } map) return;
        var shop = _viewModel.SelectedShop;
        var pin = shop is null ? null : map.Pins.FirstOrDefault(item => item.Tag is Store store && store.ShopId == shop.Id);
        map.ShowInfoWindow(pin, shop is null ? null : new MapPinDetails(shop.Name,
            $"{shop.DistanceMeters} 米  {_viewModel.SelectedRating}  {_viewModel.SelectedBusinessHours}",
            Handler?.MauiContext?.Services.GetService<Services.Shops.ShopRegistrationService>()?.PublicUrl($"api/shops/{shop.Id}/design-public/logo") ?? shop.CoverImageUrl,
            !string.IsNullOrWhiteSpace(shop.Phone),
            !string.IsNullOrWhiteSpace(shop.WeChatId) || !string.IsNullOrWhiteSpace(shop.WeChatQrUrl), HasCoordinates(shop), Math.Min(260,Math.Max(0,map.Height)*.62)));
    }

    private async void OnInfoWindowAction(object? sender, bool openProducts)
    {
        if (openProducts) await _viewModel.OpenFeaturedCommand.ExecuteAsync(null);
        else _viewModel.ClearShopCommand.Execute(null);
    }

    private void OnPinClicked(object? sender, MapPinClickedEventArgs e)
    {
        e.Handled = true;
        if (e.Pin.Tag is Store store) _viewModel.SelectPin(store.ShopId);
    }
}
