#nullable enable

using System.Diagnostics;
using Android.OS;
using EShop.Maui.Amap;
using Microsoft.Maui.Devices.Sensors;
using Microsoft.Maui.Handlers;
using AmapCore = Com.Amap.Api.Maps.AMap;
using AmapMapView = Com.Amap.Api.Maps.MapView;
using CameraPosition = Com.Amap.Api.Maps.Model.CameraPosition;
using CameraUpdateFactory = Com.Amap.Api.Maps.CameraUpdateFactory;
using LatLng = Com.Amap.Api.Maps.Model.LatLng;
using MarkerOptions = Com.Amap.Api.Maps.Model.MarkerOptions;
using MyLocationStyle = Com.Amap.Api.Maps.Model.MyLocationStyle;
using NativeMarker = Com.Amap.Api.Maps.Model.Marker;

namespace EShop.Maui.Amap;

/// <summary>
/// 把跨平台的 <see cref="NativeMap"/> 落到高德 Android MapView 上。
///
/// 存在的根本原因：MAUI 官方 <c>Microsoft.Maui.Controls.Maps</c> 的 Android 实现
/// 硬绑 Google Maps SDK，没有 provider 抽象层，无法通过换 Key 切到高德，
/// 因此只能自带 View + Handler。本类仅在 MAP_AMAP 编译符号下参与构建。
/// </summary>
public sealed partial class AmapMapHandler : ViewHandler<INativeMap, AmapMapView>
{
    public static IPropertyMapper<INativeMap, AmapMapHandler> Mapper =
        new PropertyMapper<INativeMap, AmapMapHandler>(ViewHandler.ViewMapper)
        {
            [nameof(INativeMap.Pins)] = MapPins,
            [nameof(NativeMap.InfoWindowPin)] = (handler, _) => handler.UpdateInfoWindow(),
            [nameof(INativeMap.Region)] = MapRegion,
            [nameof(INativeMap.IsScrollEnabled)] = MapIsScrollEnabled,
            [nameof(INativeMap.IsZoomEnabled)] = MapIsZoomEnabled,
            [nameof(INativeMap.IsShowingUser)] = MapIsShowingUser,
        };

    public static CommandMapper<INativeMap, AmapMapHandler> CommandMapper =
        new(ViewHandler.ViewCommandMapper);

    /// <summary>原生 Marker 反查业务 Pin，点击事件需要还原成跨平台对象。</summary>
    private readonly Dictionary<string, MapPin> _markerToPin = new();

    /// <summary>业务 Pin 对应的原生 Marker，重建标注时用于逐个 Remove。</summary>
    private readonly Dictionary<MapPin, NativeMarker> _pinToMarker = new();

    private AmapCore? _map;

    private MarkerClickListener? _markerListener;
    private CameraListener? _cameraListener;
    private UserLocationListener? _locationListener;
    private MapLoadedListener? _loadedListener;
    private MapTouchListener? _touchListener;
    private LatLng? _requestedRegion;
    private bool _awaitingRegion;

    public AmapMapHandler()
        : base(Mapper, CommandMapper)
    {
    }

    protected override AmapMapView CreatePlatformView()
    {
        // 高德 SDK 8.1.0+ 要求任何接口调用前先做隐私合规声明，否则可能崩溃或白屏。
        // 这里只做兜底尝试；真正的用户同意必须在 App 启动流程里完成，见 AmapCompliance。
        if (!AmapCompliance.IsDeclared && !AmapCompliance.TryDeclare(Context))
        {
            // 高德绑定引入了 Android.OS.Debug，与 System.Diagnostics.Debug 冲突，须全限定。
            System.Diagnostics.Debug.WriteLine(
                "[AMAP] 隐私合规声明未完成，地图可能白屏或直接崩溃。请在 App 启动时弹出隐私政策，" +
                "用户同意后设置 AmapCompliance.HasShownPrivacyPolicy / HasUserAgreed 为 true。");
        }

        var mapView = new AmapMapView(Context);

        // 必须显式调用 OnCreate，否则 OpenGL 上下文未初始化，表现为整块白屏。
        // 传空 Bundle 即可，MAUI 场景下没有 Activity 的 savedInstanceState 可传。
        mapView.OnCreate(new Bundle());

        _map = mapView.Map;

        if (_map is not null)
        {
            if (_map.UiSettings is { } controls)
            {
                controls.ScaleControlsEnabled = true;
                controls.MyLocationButtonEnabled = VirtualView.ShowLocationButton;
            }
            // Keep browsing stable; the SDK's location button recenters on demand.
            var locationStyle = new MyLocationStyle();
            locationStyle.InvokeMyLocationType(MyLocationStyle.LocationTypeFollowNoCenter);
            locationStyle.InvokeInterval(5000);
            _map.MyLocationStyle = locationStyle;
            _locationListener = new UserLocationListener(this);
            _map.SetOnMyLocationChangeListener(_locationListener);
            _loadedListener = new MapLoadedListener(this);
            _map.SetOnMapLoadedListener(_loadedListener);
            _touchListener = new MapTouchListener(this);
            _map.SetOnMapTouchListener(_touchListener);
            _markerListener = new MarkerClickListener(this);
            _map.SetOnMarkerClickListener(_markerListener);
            _cameraListener = new CameraListener(this);
            _map.SetOnCameraChangeListener(_cameraListener);
            _map.SetOnMapClickListener(_cameraListener);
            _infoWindow = new ShopInfoWindowAdapter(this);
            _map.SetInfoWindowAdapter(_infoWindow);
        }

        AmapViewRegistry.Register(mapView);
        AmapViewRegistry.ActivityVisibilityChanged += OnActivityVisibilityChanged;

        return mapView;
    }

    protected override void DisconnectHandler(AmapMapView platformView)
    {
        AmapViewRegistry.ActivityVisibilityChanged -= OnActivityVisibilityChanged;
        // 先摘监听再注销生命周期，避免销毁过程中回调打到已失效的映射表。
        if (_map is not null)
        {
            _map.MyLocationEnabled = false;
            _map.SetOnMyLocationChangeListener(null);
            _map.SetOnMapLoadedListener(null!);
            _map.SetOnMapTouchListener(null!);
            _map.SetOnMarkerClickListener(null!);
            _map.SetOnCameraChangeListener(null!);
            _map.SetOnMapClickListener(null!);
            _map.SetInfoWindowAdapter(null);
        }

        AmapViewRegistry.Unregister(platformView);

        _shownMarker = null;
        ClearMarkers();
        _infoWindow?.Dispose();
        _infoWindow = null;

        _map = null;
        _markerListener = null;
        _cameraListener?.Dispose();
        _cameraListener = null;
        _locationListener?.Dispose();
        _locationListener = null;
        _loadedListener?.Dispose();
        _loadedListener = null;
        _touchListener?.Dispose();_touchListener=null;_requestedRegion=null;_awaitingRegion=false;

        base.DisconnectHandler(platformView);
    }

    private static void MapPins(AmapMapHandler handler, INativeMap virtualView)
    {
        var map = handler._map;
        if (map is null)
        {
            return;
        }

        handler._shownMarker?.HideInfoWindow();
        handler._shownMarker = null;
        handler.ClearMarkers();

        foreach (var pin in virtualView.Pins)
        {
            // Pin.Location 是 WGS-84，高德要 GCJ-02。转换只做这一次。
            var (latitude, longitude) = CoordinateConverter.FromWgs84(
                pin.Location.Latitude,
                pin.Location.Longitude,
                MapProviderInfo.NativeCoordinateSystem);

            // 高德绑定的 MarkerOptions 用 Invoke* 前缀（对应 Java 的 position()/title() 链式方法），
            // 而非 Google 风格的 Set*。这些是绑定器对 Java 链式 setter 的命名结果。
            var options = new MarkerOptions();
            options.InvokePosition(new LatLng(latitude, longitude));

            // 高德的 title/snippet 对应原生信息窗标题与副标题，为空时不设置，避免信息窗出现空行。
            if (!string.IsNullOrEmpty(pin.Label))
            {
                options.InvokeTitle(pin.Label);
            }

            if (!string.IsNullOrEmpty(pin.Address))
            {
                options.InvokeSnippet(pin.Address);
            }

            var marker = map.AddMarker(options);
            if (marker is null)
            {
                continue;
            }

            if (marker.Id is { } id) handler._markerToPin[id] = pin;
            handler._pinToMarker[pin] = marker;
        }

        handler.UpdateInfoWindow();
    }

    private static void MapRegion(AmapMapHandler handler, INativeMap virtualView)
    {
        var region = virtualView.Region;
        var map = handler._map;

        if (region is null || map is null)
        {
            return;
        }
#if DEBUG
        global::Android.Util.Log.Info("eShop.MapRegion",$"Apply center={region.Center.Latitude:R},{region.Center.Longitude:R} main={MainThread.IsMainThread}");
#endif

        var (latitude, longitude) = CoordinateConverter.FromWgs84(
            region.Center.Latitude,
            region.Center.Longitude,
            MapProviderInfo.NativeCoordinateSystem);

        // 经度跨度优先：横向通常是屏幕长边，按它算缩放级别更贴近视觉预期。
        var delta = region.LongitudeDelta > 0 ? region.LongitudeDelta : region.LatitudeDelta;

        handler._requestedRegion=new LatLng(latitude,longitude);handler._awaitingRegion=true;
        map.MoveCamera(CameraUpdateFactory.NewLatLngZoom(handler._requestedRegion, RegionToZoom(delta)));
    }

    private static void MapIsScrollEnabled(AmapMapHandler handler, INativeMap virtualView)
    {
        // 高德绑定的 UiSettings 把手势开关暴露为读写属性，而非 Google 风格的 SetXxx 方法。
        if (handler._map?.UiSettings is { } uiSettings)
        {
            uiSettings.ScrollGesturesEnabled = virtualView.IsScrollEnabled;
        }
    }

    private static void MapIsZoomEnabled(AmapMapHandler handler, INativeMap virtualView)
    {
        if (handler._map?.UiSettings is { } uiSettings)
        {
            uiSettings.ZoomGesturesEnabled = virtualView.IsZoomEnabled;
        }
    }

    private static void MapIsShowingUser(AmapMapHandler handler, INativeMap virtualView)
    {
        // 开启蓝点需要 ACCESS_FINE_LOCATION 运行时权限，未授权时高德内部会忽略，不抛异常。
        if (handler._map is { } map)
        {
            map.MyLocationEnabled = virtualView.IsShowingUser && AmapViewRegistry.IsResumed;
            if (map.MyLocationEnabled)
            {
                // Enabling/resuming the SDK location layer can restore its default
                // tracking mode. The blue dot must never own the browsing camera.
                var style = new MyLocationStyle();
                style.InvokeMyLocationType(MyLocationStyle.LocationTypeFollowNoCenter);
                style.InvokeInterval(5000);
                map.MyLocationStyle = style;
            }
            // Disabling the location layer also hides the SDK button. Reapply
            // its visibility after enabling the layer (including tab/resume).
            if (map.UiSettings is { } controls)
                controls.MyLocationButtonEnabled = virtualView.IsShowingUser && virtualView.ShowLocationButton;
        }
    }

    private void OnActivityVisibilityChanged() => MapIsShowingUser(this, VirtualView);

    private sealed class UserLocationListener(AmapMapHandler handler) : Java.Lang.Object,
        AmapCore.IOnMyLocationChangeListener
    {
        public void OnMyLocationChange(global::Android.Locations.Location? location)
        {
            if (location is null || !AmapViewRegistry.IsResumed ||
                handler.VirtualView is not NativeMap view || !view.IsShowingUser) return;
            if (location.Extras?.GetInt(MyLocationStyle.ErrorCode, 0) is > 0)
            {
                view.NotifyLocationFailed();
                return;
            }
#if DEBUG
            global::Android.Util.Log.Info("eShop.MapRegion", $"Device location received style={handler._map?.MyLocationStyle?.MyLocationType}");
#endif
            var (latitude, longitude) = CoordinateConverter.Gcj02ToWgs84(location.Latitude, location.Longitude);
            view.NotifyUserLocationChanged(new Location(latitude, longitude));
        }
    }

    /// <summary>
    /// 把 MAUI 的经纬度跨度近似换算成高德 zoom 级别。
    ///
    /// 高德只接受 3~20 的整数级 zoom，不接受跨度，因此必须换算。推导基于 Web 墨卡托：
    /// zoom 级下每像素覆盖 360 / (256 * 2^zoom) 度，按 1080px 参考宽度反解。
    /// 这是工程近似而非精确等价，视觉密度与原 Google 版接近即可，不追求逐像素一致。
    /// </summary>
    private static float RegionToZoom(double longitudeDelta)
    {
        const double referenceWidthPx = 1080d;

        if (longitudeDelta <= 0)
        {
            return 15f;
        }

        var zoom = Math.Log(360d * referenceWidthPx / (256d * longitudeDelta), 2d);

        return (float)Math.Clamp(zoom, 3, 20);
    }

    private void ClearMarkers()
    {
        foreach (var marker in _pinToMarker.Values)
        {
            try
            {
                marker.Remove();
            }
            catch (Java.Lang.Throwable)
            {
                // 地图已进入销毁流程时 Remove 可能失败，此时映射表随后会被整体丢弃。
            }
        }

        _markerToPin.Clear();
        _pinToMarker.Clear();
    }

    /// <summary>
    /// 高德只提供监听器接口这一个回调入口，没有 C# 事件，故需自行桥接。
    /// 继承 Java.Lang.Object 是 .NET for Android 实现 Java 接口的硬性要求。
    /// </summary>
    private sealed class MarkerClickListener : Java.Lang.Object, AmapCore.IOnMarkerClickListener
    {
        private readonly AmapMapHandler _handler;

        public MarkerClickListener(AmapMapHandler handler) => _handler = handler;

        public bool OnMarkerClick(NativeMarker? marker)
        {

            if (marker?.Id is { } id && _handler._markerToPin.TryGetValue(id, out var pin))
            {
                _handler.VirtualView.NotifyPinClicked(pin);
                _handler.PanToFitInfoWindow(marker);

                // 返回 true 表示事件已消费，高德不再弹默认信息窗，
                // 与原 Google 版 e.HideInfoWindow = true 的行为对齐。
                return true;
            }

            return false;
        }
    }

    private sealed class MapTouchListener(AmapMapHandler handler):Java.Lang.Object,AmapCore.IOnMapTouchListener
    {
        public void OnTouch(global::Android.Views.MotionEvent? motion)
        {if(motion?.ActionMasked==global::Android.Views.MotionEventActions.Down)handler._awaitingRegion=false;}
    }
    private sealed class MapLoadedListener(AmapMapHandler handler):Java.Lang.Object,AmapCore.IOnMapLoadedListener
    {
        public void OnMapLoaded()
        {
            // The SDK can reset its default camera after the initial property mapping.
            // Reapply the actual requested region once its native map has finished loading.
            if(handler.VirtualView is {} view&&handler._map is not null)MapRegion(handler,view);
        }
    }
    private sealed class CameraListener(AmapMapHandler handler) : Java.Lang.Object,
        AmapCore.IOnCameraChangeListener, AmapCore.IOnMapClickListener
    {
        public void OnCameraChange(CameraPosition? position) { }

        public void OnMapClick(LatLng? position)
        {
            if (handler.VirtualView is NativeMap view) view.NotifyMapTapped();
        }

        public void OnCameraChangeFinish(CameraPosition? position)
        {
            if (position?.Target is not { } center || handler.VirtualView is not NativeMap view) return;
#if DEBUG
            global::Android.Util.Log.Info("eShop.MapRegion", $"Camera finished lat={center.Latitude:R} lng={center.Longitude:R} awaiting={handler._awaitingRegion}");
#endif
            if(handler._awaitingRegion&&handler._requestedRegion is {} requested)
            {
                if(Math.Abs(center.Latitude-requested.Latitude)>.001||Math.Abs(center.Longitude-requested.Longitude)>.001)
                {view.NotifyRegionStatus(false);return;}
                handler._awaitingRegion=false;
            }
            view.NotifyRegionStatus(true);
            // Fitting a selected card above the directory is presentation only.
            if(DateTimeOffset.UtcNow<handler._infoWindowCameraUntil)return;
            var (latitude, longitude) = CoordinateConverter.Gcj02ToWgs84(center.Latitude, center.Longitude);
            view.NotifyCameraIdle(new Location(latitude, longitude));
        }
    }
}
