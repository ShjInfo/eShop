namespace eShop.ClientApp.Views;

// Keeps voucher-grid cells flat. The shared entry mapper only knows its own class ids,
// so the voucher class id is registered here instead of growing that list.
internal static class VoucherEntryCells
{
    private static bool _registered;

    internal static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("VoucherEntryCells", (handler, view) =>
        {
            if (view is not Entry entry || entry.ClassId != "VoucherCellEntry")
                return;
#if ANDROID
            handler.PlatformView.Background = null;
#elif IOS || MACCATALYST
            handler.PlatformView.BorderStyle = UIKit.UITextBorderStyle.None;
#elif WINDOWS
            handler.PlatformView.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
            handler.PlatformView.Resources["TextControlBorderThemeThickness"] = new Microsoft.UI.Xaml.Thickness(0);
            handler.PlatformView.Resources["TextControlBorderThemeThicknessFocused"] = new Microsoft.UI.Xaml.Thickness(0);
#endif
        });
    }
}
