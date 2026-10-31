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

    public MapView(MapViewModel viewModel)
    {
        _viewModel = viewModel;

        BindingContext = viewModel;
        InitializeComponent();

        // MapViewModel 是 Singleton 而本页是 Transient，订阅后不退订会让 ViewModel
        // 长期持有页面引用造成泄漏，因此 Loaded/Unloaded 成对处理。
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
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
        if (e.PropertyName == nameof(MapViewModel.Stores))
        {
            ProjectStores(_viewModel.Stores);
        }
        else if (e.PropertyName == nameof(MapViewModel.IsShowingUser) && _mapControl is not null)
        {
            _mapControl.IsShowingUser = _viewModel.IsShowingUser;
        }
        else if (e.PropertyName == nameof(MapViewModel.MapCenter) &&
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
            IsShowingUser = _viewModel.IsShowingUser,
        };

        _mapControl.PinClicked += OnPinClicked;

        // 先设属性再挂载：此时 Handler 尚未创建，属性变更不会触发原生调用；
        // 控件进入可视树时 Handler 会一次性把所有属性映射到原生视图，避免竞态。
        ProjectStores(_viewModel.Stores);

        if (_viewModel.MapCenter is not null)
        {
            CenterMap(_viewModel.MapCenter);
        }

        ContentHost.Content = _mapControl;

        return true;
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
            _mapControl.Pins = Array.Empty<MapPin>();
            if (_viewModel.MapCenter is not null)
            {
                CenterMap(_viewModel.MapCenter);
            }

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
        _mapControl.Region = ComputeRegion(pins);
    }

    private void CenterMap(Location location)
    {
        _mapControl!.Region = MapRegion.FromCenter(
            new GeoPoint(location.Latitude, location.Longitude),
            0.01);
    }

    /// <summary>
    /// 单点时以该点为中心、跨度 0.01，与原 Google 版 XAML 里硬编码的 MapSpan 保持一致，
    /// 视觉缩放级别不会有明显跳变。多点时用包围盒粗略框定视野。
    /// </summary>
    private static MapRegion ComputeRegion(IReadOnlyList<MapPin> pins)
    {
        if (pins.Count == 1)
        {
            return MapRegion.FromCenter(pins[0].Location, 0.01);
        }

        var minLat = pins.Min(p => p.Location.Latitude);
        var maxLat = pins.Max(p => p.Location.Latitude);
        var minLon = pins.Min(p => p.Location.Longitude);
        var maxLon = pins.Max(p => p.Location.Longitude);

        return new MapRegion(
            new GeoPoint((minLat + maxLat) / 2, (minLon + maxLon) / 2),
            Math.Max(maxLat - minLat, 0.01),
            Math.Max(maxLon - minLon, 0.01));
    }

    /// <summary>
    /// 与原 Google 版语义对齐：原来点击大头针调用 pin.Location.OpenMapsAsync() 唤起系统地图。
    /// 国内设备没有 GMS 时 geo: intent 会失败，故改为按厂商 scheme 唤起，未装客户端时降级到 H5。
    /// </summary>
    private async void OnPinClicked(object? sender, MapPinClickedEventArgs e)
    {
        e.Handled = true;

        try
        {
            await ExternalMapLauncher.OpenPinAsync(e.Pin.Location, e.Pin.Label, e.Pin.Address).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // async void 里未捕获的异常会直接终止进程，必须在此兜住。
            System.Diagnostics.Debug.WriteLine($"[AMAP] 唤起外部地图失败：{ex}");
        }
    }
}
