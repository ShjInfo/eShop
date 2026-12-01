#nullable enable

using System.Collections.ObjectModel;
using Microsoft.Maui.Devices.Sensors;

namespace EShop.Maui.Amap;

/// <summary>
/// 跨平台地图控件。<b>仅在启用国内地图厂商（如 MapProvider=Amap）时使用</b>，
/// 默认的 Google 路径仍走 MAUI 官方 <c>maps:Map</c>，两者互不影响。
///
/// 之所以需要这个自定义控件：MAUI 官方 Map 的 Android 实现硬绑 Google Maps SDK，
/// 没有 provider 抽象层可插拔，因此接入高德必须自带一个 View + Handler。
/// </summary>
public class NativeMap : View, INativeMap
{
    public bool ShowLocationButton { get; set; } = true;
    public static readonly BindableProperty PinsProperty =
        BindableProperty.Create(
            nameof(Pins),
            typeof(IList<MapPin>),
            typeof(NativeMap),
            defaultValue: null,
            defaultBindingMode: BindingMode.OneWay,
            propertyChanged: (b, _, _) => Notify(b, nameof(Pins)));

    public static readonly BindableProperty RegionProperty =
        BindableProperty.Create(
            nameof(Region),
            typeof(MapRegion),
            typeof(NativeMap),
            defaultValue: null,
            defaultBindingMode: BindingMode.OneWay,
            propertyChanged: (b, _, _) => Notify(b, nameof(Region)));

    public static readonly BindableProperty IsScrollEnabledProperty =
        BindableProperty.Create(
            nameof(IsScrollEnabled),
            typeof(bool),
            typeof(NativeMap),
            defaultValue: true,
            propertyChanged: (b, _, _) => Notify(b, nameof(IsScrollEnabled)));

    public static readonly BindableProperty IsZoomEnabledProperty =
        BindableProperty.Create(
            nameof(IsZoomEnabled),
            typeof(bool),
            typeof(NativeMap),
            defaultValue: true,
            propertyChanged: (b, _, _) => Notify(b, nameof(IsZoomEnabled)));

    public static readonly BindableProperty IsShowingUserProperty =
        BindableProperty.Create(
            nameof(IsShowingUser),
            typeof(bool),
            typeof(NativeMap),
            defaultValue: false,
            propertyChanged: (b, _, _) => Notify(b, nameof(IsShowingUser)));

    private readonly ObservableCollection<MapPin> _fallbackPins = new();

    public NativeMap()
    {
        // 未绑定时给一个可写的空集合，避免 Pins 为 null 导致 Handler 侧空引用。
        SetValue(PinsProperty, _fallbackPins);
    }

    public IList<MapPin> Pins
    {
        get => (IList<MapPin>?)GetValue(PinsProperty) ?? _fallbackPins;
        set => SetValue(PinsProperty, value);
    }

    public MapRegion? Region
    {
        get => (MapRegion?)GetValue(RegionProperty);
        set => SetValue(RegionProperty, value);
    }

    public bool IsScrollEnabled
    {
        get => (bool)GetValue(IsScrollEnabledProperty);
        set => SetValue(IsScrollEnabledProperty, value);
    }

    public bool IsZoomEnabled
    {
        get => (bool)GetValue(IsZoomEnabledProperty);
        set => SetValue(IsZoomEnabledProperty, value);
    }

    public bool IsShowingUser
    {
        get => (bool)GetValue(IsShowingUserProperty);
        set => SetValue(IsShowingUserProperty, value);
    }

    public MapPin? InfoWindowPin { get; private set; }
    public MapPinDetails? InfoWindowDetails { get; private set; }
    public event EventHandler<bool>? InfoWindowAction;
    public event EventHandler<string>? InfoWindowContact;

    public void ShowInfoWindow(MapPin? pin, MapPinDetails? details = null)
    {
        InfoWindowPin = pin;
        InfoWindowDetails = details;
        Handler?.UpdateValue(nameof(InfoWindowPin));
    }

    internal void NotifyInfoWindowAction(bool openProducts) => InfoWindowAction?.Invoke(this, openProducts);
    internal void NotifyInfoWindowContact(string action) => InfoWindowContact?.Invoke(this, action);

    /// <summary>用户点击标注点时触发。</summary>
    public event EventHandler<MapPinClickedEventArgs>? PinClicked;

    public event EventHandler<Location>? CameraIdle;
    /// <summary>Device position in WGS-84, independent of the current camera center.</summary>
    public event EventHandler<Location>? UserLocationChanged;
    public event EventHandler? LocationFailed;
    public event EventHandler? MapTapped;
    public event EventHandler<bool>? RegionStatusChanged;
    internal void NotifyRegionStatus(bool ready)=>RegionStatusChanged?.Invoke(this,ready);

    internal void NotifyCameraIdle(Location center) => CameraIdle?.Invoke(this, center);
    internal void NotifyMapTapped() => MapTapped?.Invoke(this, EventArgs.Empty);
    internal void NotifyUserLocationChanged(Location location) => UserLocationChanged?.Invoke(this, location);
    internal void NotifyLocationFailed() => LocationFailed?.Invoke(this, EventArgs.Empty);

    public void NotifyPinClicked(MapPin pin) =>
        PinClicked?.Invoke(this, new MapPinClickedEventArgs(pin));

    /// <summary>只把真正变化的那个属性推给 Handler，避免一次变更触发全量重绘。</summary>
    private static void Notify(BindableObject bindable, string propertyName)
    {
        if (bindable is NativeMap map)
        {
            map.Handler?.UpdateValue(propertyName);
        }
    }
}

public sealed class MapPinClickedEventArgs(MapPin pin) : EventArgs
{
    public MapPin Pin { get; } = pin;

    /// <summary>置为 true 可阻止默认的「唤起外部地图 App」行为。</summary>
    public bool Handled { get; set; }
}

public sealed record MapPinDetails(string Name, string Summary, string? CoverUrl,
    bool HasPhone = false, bool HasWechat = false, bool CanNavigate = false, double BottomInsetDp = 0);
