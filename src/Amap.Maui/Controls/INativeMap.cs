#nullable enable

namespace EShop.Maui.Amap;

/// <summary>
/// 地图控件的跨平台契约。各地图厂商的 Handler 面向此接口实现，
/// 因此更换厂商时 XAML 与 ViewModel 均无需改动。
/// </summary>
public interface INativeMap : IView
{
    IList<MapPin> Pins { get; }

    MapRegion? Region { get; set; }

    bool IsScrollEnabled { get; set; }

    bool IsZoomEnabled { get; set; }

    bool IsShowingUser { get; set; }
    bool ShowLocationButton => true;

    /// <summary>由 Handler 调用，把原生点击事件冒泡到跨平台事件。</summary>
    void NotifyPinClicked(MapPin pin);
}
