using eShop.ClientApp.Services.PersonalLedger;

namespace eShop.ClientApp.Views;

// A separate opaque layer covers each ledger page, including children and modal AI content.
internal static class LedgerPrivacyGate
{
    private static readonly List<WeakReference<LedgerPrivacy>> Sessions = [];
    internal static LedgerPrivacy ForOwner(string owner)
    {
        var key = "ledger-privacy-v1-" + LedgerEntry.Key("privacy-owner", owner);
        return new LedgerPrivacy(() => SecureStorage.Default.GetAsync(key), value => SecureStorage.Default.SetAsync(key, value));
    }
    public static void Register(LedgerPrivacy privacy)
    {
        Sessions.RemoveAll(x => !x.TryGetTarget(out _)); Sessions.Add(new(privacy));
    }
    public static void LockAll()
    {
        foreach (var reference in Sessions.ToArray()) if (reference.TryGetTarget(out var session)) session.Lock();
    }
    public static void Attach(ContentPage page, LedgerPrivacy privacy, bool root = false, Func<View> headerAction = null)
    {
        if (root)
        {
            bool bound = false;
            page.Loaded += (_, _) =>
            {
                if (bound || page.Window is null) return; bound = true;
                var weak = new WeakReference<LedgerPrivacy>(privacy);
                void Lock(object sender, EventArgs args) { if (weak.TryGetTarget(out var session)) session.Lock(); }
                page.Window.Stopped += Lock;
#if WINDOWS
                page.Window.Deactivated += Lock;
#endif
            };
        }
        var body = page.Content; page.Content = null;
        var grid = new Grid(); grid.Add(body);
        var password = new Entry { IsPassword = true, Placeholder = "输入本机隐私密码", MaxLength = 128, FontSize = 14, ReturnType = ReturnType.Go };
        var notice = BusinessPageTypography.Body("");
        var unlock = new Button { Text = "解锁小账本", FontSize = 14, MinimumHeightRequest = 44, BackgroundColor = Color.FromArgb("#176C5F"), TextColor = Colors.White };
        var form = new VerticalStackLayout { Padding = 24, Spacing = 14, MaximumWidthRequest = 440, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            Children = { BusinessPageTypography.Section("小账本已锁定"), BusinessPageTypography.Body("流水、凭据和操作表单已隐藏。隐私密码仅用于本机，不影响平台登录。"), password, unlock, notice } };
        var cover = new ScrollView { BackgroundColor = Colors.White, Content = form, ZIndex = 10000 };
        grid.Add(cover); page.Content = LedgerPageNavigation.Wrap(page, grid, root, headerAction);
        async Task Unlock()
        {
            if (!unlock.IsEnabled) return;
            unlock.IsEnabled = false;
            try { await privacy.UnlockAsync(password.Text); password.Text = ""; notice.Text = ""; }
            catch (Exception ex) { notice.Text = ex is FormatException or InvalidOperationException ? ex.Message : "安全存储暂不可用，请重试。"; }
            finally { password.Text = ""; unlock.IsEnabled = true; }
        }
        unlock.Clicked += async (_, _) => await Unlock(); password.Completed += async (_, _) => await Unlock();
        void Update() => page.Dispatcher.Dispatch(() => { body.IsVisible = !privacy.IsLocked; cover.IsVisible = privacy.IsLocked; if (privacy.IsLocked) password.Text = ""; });
        page.Appearing += (_, _) => { privacy.Changed += Update; Update(); };
        page.Disappearing += (_, _) => { privacy.Changed -= Update; password.Text = ""; };
        body.IsVisible = false;
    }
}
