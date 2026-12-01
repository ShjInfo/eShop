#nullable enable

using Android.OS;
using AmapMapView = Com.Amap.Api.Maps.MapView;

namespace EShop.Maui.Amap;

/// <summary>
/// 存活的高德 MapView 注册表，供 MAUI 生命周期事件统一驱动。
///
/// 为什么必须有：高德 MapView 是 OpenGL 重型控件，官方要求宿主 Activity 的
/// onCreate/onResume/onPause/onDestroy/onSaveInstanceState 逐一转发，
/// 少调 onResume 会白屏，少调 onDestroy 会泄漏。MAUI 的 ViewHandler 拿不到这些回调，
/// 因此由 MauiProgram 里注册的 lambda 生命周期事件转发到这里。
///
/// 这里刻意不实现 Application.IActivityLifecycleCallbacks：该接口由绑定层生成，
/// 参数可空性与手写实现容易不一致，而项目开启了 TreatWarningsAsErrors，
/// 一旦不匹配就会直接编译失败。改用静态注册表 + lambda 事件没有这个问题。
/// </summary>
internal static class AmapViewRegistry
{
    internal static bool IsResumed { get; private set; }
    internal static event Action? ActivityVisibilityChanged;
    private static readonly List<WeakReference<AmapMapView>> LiveMaps = new();

    private static readonly object SyncRoot = new();

    public static void Register(AmapMapView mapView)
    {
        lock (SyncRoot)
        {
            LiveMaps.Add(new WeakReference<AmapMapView>(mapView));
        }
        // Consent and Shell navigation can create the map after Activity.OnResume.
        // Such a view will not receive another activity callback until the app is
        // backgrounded; initialize its renderer now instead of leaving it paused.
        if (IsResumed) mapView.OnResume();
    }

    public static void Unregister(AmapMapView mapView)
    {
        lock (SyncRoot)
        {
            LiveMaps.RemoveAll(entry => !entry.TryGetTarget(out var target) || ReferenceEquals(target, mapView));
        }
    }

    public static void Resume()
    {
        IsResumed = true;
        ForEach(mapView => mapView.OnResume());
        ActivityVisibilityChanged?.Invoke();
    }

    public static void Pause()
    {
        IsResumed = false;
        ActivityVisibilityChanged?.Invoke();
        ForEach(mapView => mapView.OnPause());
    }

    public static void Destroy() => ForEach(mapView => mapView.OnDestroy());

    public static void LowMemory() => ForEach(mapView => mapView.OnLowMemory());

    public static void SaveInstanceState(Bundle outState) =>
        ForEach(mapView => mapView.OnSaveInstanceState(outState));

    /// <summary>
    /// 在锁内取快照后遍历：回调中可能触发 Unregister，直接遍历集合会抛修改异常。
    /// 顺带回收已被 GC 的弱引用，防止列表无限增长。
    /// </summary>
    private static void ForEach(Action<AmapMapView> action)
    {
        AmapMapView[] snapshot;

        lock (SyncRoot)
        {
            var alive = new List<AmapMapView>(LiveMaps.Count);

            for (var i = LiveMaps.Count - 1; i >= 0; i--)
            {
                if (LiveMaps[i].TryGetTarget(out var target))
                {
                    alive.Add(target);
                }
                else
                {
                    LiveMaps.RemoveAt(i);
                }
            }

            snapshot = alive.ToArray();
        }

        foreach (var mapView in snapshot)
        {
            try
            {
                action(mapView);
            }
            catch (Java.Lang.Throwable)
            {
                // 单个实例转发失败不应影响其余地图与宿主 Activity。
            }
        }
    }
}
