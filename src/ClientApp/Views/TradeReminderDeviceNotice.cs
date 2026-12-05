namespace eShop.ClientApp.Views;

internal static class TradeReminderDeviceNotice
{
#if WINDOWS
    private static bool _registered;
#endif

    internal static async Task<bool> TryEnableAsync()
    {
        try
        {
#if ANDROID
            if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
                await Permissions.RequestAsync<NotificationPermission>() != PermissionStatus.Granted)
                return false;
            return Manager?.AreNotificationsEnabled() == true;
#elif WINDOWS
            if (!Microsoft.Windows.AppNotifications.AppNotificationManager.IsSupported()) return false;
            var manager = Microsoft.Windows.AppNotifications.AppNotificationManager.Default;
            if (!_registered)
            {
                manager.Register();
                _registered = true;
            }
            return manager.Setting == Microsoft.Windows.AppNotifications.AppNotificationSetting.Enabled;
#else
            await Task.CompletedTask;
            return false;
#endif
        }
        catch (Exception) { return false; }
    }

    internal static bool Show()
    {
        try
        {
#if ANDROID
            var manager = Manager;
            if (manager?.AreNotificationsEnabled() != true) return false;
            const string channel = "trade-reminders";
            var context = Android.App.Application.Context;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                manager.CreateNotificationChannel(new Android.App.NotificationChannel(channel, "交易提醒", Android.App.NotificationImportance.Default));
            var notice = new AndroidX.Core.App.NotificationCompat.Builder(context, channel)
                .SetContentTitle("新的交易提醒").SetContentText("请打开街商汇查看。")
                .SetSmallIcon(Android.Resource.Drawable.IcDialogInfo).SetAutoCancel(true).Build();
            manager.Notify(1051, notice);
            return true;
#elif WINDOWS
            var manager = Microsoft.Windows.AppNotifications.AppNotificationManager.Default;
            if (!_registered || manager.Setting != Microsoft.Windows.AppNotifications.AppNotificationSetting.Enabled) return false;
            manager.Show(new Microsoft.Windows.AppNotifications.Builder.AppNotificationBuilder()
                .AddText("新的交易提醒").AddText("请打开街商汇查看。").BuildNotification());
            return true;
#else
            return false;
#endif
        }
        catch (Exception) { return false; }
    }

#if ANDROID
    private static Android.App.NotificationManager? Manager =>
        Android.App.Application.Context.GetSystemService(Android.Content.Context.NotificationService) as Android.App.NotificationManager;

    private sealed class NotificationPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(Android.Manifest.Permission.PostNotifications, true)];
    }
#endif
}