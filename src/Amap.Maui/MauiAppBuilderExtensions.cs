using Microsoft.Maui.LifecycleEvents;

namespace EShop.Maui.Amap;

public static class MauiAppBuilderExtensions
{
    public static MauiAppBuilder UseAmapMap(this MauiAppBuilder builder)
    {
        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<NativeMap, AmapMapHandler>());

        builder.ConfigureLifecycleEvents(
            lifecycle => lifecycle.AddAndroid(
                android => android
                    .OnResume(_ => AmapViewRegistry.Resume())
                    .OnPause(_ => AmapViewRegistry.Pause())
                    .OnDestroy(_ => AmapViewRegistry.Destroy())
                    .OnSaveInstanceState((_, state) => AmapViewRegistry.SaveInstanceState(state))));

        return builder;
    }
}
