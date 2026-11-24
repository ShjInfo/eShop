using System.Diagnostics;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.Services.Feedback;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp;

public partial class App : Application
{
#if DEBUG && WINDOWS
    private static bool IsCatalogPreview => Environment.GetEnvironmentVariable("ESHOP_CATALOG_PREVIEW") == "1";
    private static bool IsCatalogLiveAcceptance => Environment.GetEnvironmentVariable("ESHOP_CATALOG_LIVE_ACCEPTANCE") == "1";
#endif
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly INavigationService _navigationService;
    private readonly ISettingsService _settingsService;
    private readonly ITheme _theme;
    private readonly IUserFeedbackService _feedback;
    private bool _reportStarted;
#if ANDROID
    private readonly TaskCompletionSource _mainPageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
#endif
    private readonly eShop.ClientApp.Services.Updates.AppUpdateService _updates;
    private readonly eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore _errors;

    public App(
        ISettingsService settingsService, IAppEnvironmentService appEnvironmentService,
        INavigationService navigationService,
        ITheme theme, IUserFeedbackService feedback,eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore errors,
        eShop.ClientApp.Services.Updates.AppUpdateService updates)
    {
        _settingsService = settingsService;
        _appEnvironmentService = appEnvironmentService;
        _navigationService = navigationService;
        _theme = theme;
        _feedback = feedback;
        _errors=errors;
        _updates = updates;
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>
        {
            try{if(e.ExceptionObject is Exception ex)_errors.AddAsync(ex,"App.UnhandledException").GetAwaiter().GetResult();}catch{}
        };
        TaskScheduler.UnobservedTaskException+=(_,e)=>CaptureError(e.Exception,"App.UnobservedTaskException");

        InitializeComponent();

#if DEBUG && WINDOWS
        if (IsCatalogPreview || IsCatalogLiveAcceptance || Views.Development.DetailScopeAcceptance.Enabled || Views.Development.PosFocusPreview.Enabled) { Current.UserAppTheme = AppTheme.Light; return; }
#endif
        InitApp();


        Current.UserAppTheme = AppTheme.Light;
    }

    protected override Window CreateWindow(IActivationState activationState)
    {
#if DEBUG && WINDOWS
        if(Views.Development.PosFocusPreview.Enabled)
            return new Window(Views.Development.PosFocusPreview.CreateShell()) {Title="街商汇 · POS专注布局预览",Width=1280,Height=900};
        if (Views.Development.DetailScopeAcceptance.Enabled)
            return new Window(new Views.Development.DetailScopeAcceptancePage())
            { Title = "街商汇 · 旧详情作用域验收", Width = 1220, Height = 950 };
        if (IsCatalogLiveAcceptance)
            return new Window(new Views.Development.LiveCatalogAcceptancePage())
            { Title = "真实商品卡片验收 · 本机后端", Width = 1220, Height = 900 };
        if (IsCatalogPreview)
            return new Window(new Views.Development.CatalogPreviewPage())
            { Title = "商品优惠样式预览 · 模拟数据", Width = 1220, Height = 1020 };
#endif
#if ANDROID
        if (!_reportStarted)
            return new Window(new AndroidStartupPage());
#endif
        var shell = new AppShell(_navigationService);
        var window = new Window(shell);
#if WINDOWS
        // Authentication and checkout are tasks within the main window. Closing
        // either dismisses that task instead of terminating the application.
        var dismissingTask = false;
        async void OnClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
        {
            if(shell.Navigation.ModalStack.LastOrDefault() is Views.MessagePreviewPage messages)
            {
                args.Cancel=true;
                try {await messages.DismissAsync();}catch(Exception ex){CaptureError(ex,"Window.CloseMessagePreview");}
                return;
            }
            if(shell.Navigation.ModalStack.LastOrDefault() is Views.BasketPreviewPage preview)
            {
                args.Cancel=true;
                try {await preview.DismissAsync();}catch(Exception ex){CaptureError(ex,"Window.CloseBasketPreview");}
                return;
            }
            var authentication = shell.CurrentPage is Views.LoginView or Views.RegistrationView;
            var checkout = shell.CurrentPage is Views.BasketView or Views.StoreCheckoutView or Views.MyOrdersView or Views.NotificationsView;
            if (!authentication && !checkout) return;

            args.Cancel = true;
            if (dismissingTask) return;
            dismissingTask = true;
            try
            {
                if (checkout && shell.Navigation.NavigationStack.Count > 1)
                    await shell.GoToAsync("..");
                else
                    await shell.ShowMainMapAsync();
            }
            catch (Exception ex)
            {
                CaptureError(ex, "Window.DismissTask");
            }
            finally
            {
                dismissingTask = false;
            }
        }

        Microsoft.UI.Windowing.AppWindow nativeWindow = null;
        window.Created += (_, _) =>
        {
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window platformWindow)
            {
                nativeWindow = platformWindow.AppWindow;
                nativeWindow.Closing += OnClosing;
            }
        };
        window.Destroying += (_, _) =>
        {
            if (nativeWindow is not null) nativeWindow.Closing -= OnClosing;
        };
#endif
        return window;
    }

#if ANDROID
    private sealed class AndroidStartupPage : ContentPage
    {
        private readonly ProgressBar _progress = new() { ProgressColor = Color.FromArgb("#14532D") };
        private readonly Label _status = new()
        {
            Text = "后台数据加载中…",
            FontSize = 12,
            TextColor = Color.FromArgb("#14532D"),
            HorizontalTextAlignment = TextAlignment.Center
        };

        public AndroidStartupPage()
        {
            var poster = new Image { Source = "splash_android.png", Aspect = Aspect.AspectFit };
            SemanticProperties.SetDescription(poster, "街商汇启动海报");
            _progress.HandlerChanged += (_, _) =>
            {
                if (_progress.Handler?.PlatformView is global::Android.Widget.ProgressBar native)
                    native.Indeterminate = _progress.Progress < 1;
            };

            var header = new VerticalStackLayout
            {
                Padding = new Thickness(16, 12, 16, 4),
                Spacing = 4,
                Children = { _progress, _status }
            };
            var content = new Grid
            {
                BackgroundColor = Color.FromArgb("#FFF8ED"),
                RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
            };
            content.Add(header, 0, 0);
            content.Add(poster, 0, 1);
            Content = content;
        }

        public void ShowCompleted()
        {
            if (_progress.Handler?.PlatformView is global::Android.Widget.ProgressBar native)
                native.Indeterminate = false;

            _progress.Progress = 1;
            _status.Text = "数据加载完毕";
        }
    }
#endif

    private void InitApp()
    {
        const string backendModeMigrationKey = "backend_mode_migration_v2";

        if (VersionTracking.IsFirstLaunchEver)
        {
            // Backend services are the normal runtime path. Keep mock data opt-in
            // through the settings screen instead of enabling it on first launch.
            _settingsService.UseMocks = false;
        }

        // Existing installations created by older builds persisted UseMocks=true.
        // Migrate those users once so an upgrade starts against Identity and the
        // other backend services without requiring a manual settings change.
        if (!Preferences.Get(backendModeMigrationKey, false))
        {
            _settingsService.UseMocks = false;
            if (_settingsService.IdentityEndpointBase.StartsWith("http://localhost:5223", StringComparison.OrdinalIgnoreCase))
                _settingsService.IdentityEndpointBase = "https://localhost:5243";
            Preferences.Set(backendModeMigrationKey, true);
        }

        if (!_settingsService.UseMocks)
        {
            _appEnvironmentService.UpdateDependencies(_settingsService.UseMocks);
        }
    }

    protected override async void OnStart()
    {
        base.OnStart();

#if DEBUG && WINDOWS
        if (IsCatalogPreview || IsCatalogLiveAcceptance || Views.Development.DetailScopeAcceptance.Enabled || Views.Development.PosFocusPreview.Enabled) return;
#endif
        if (_reportStarted) return;
        _reportStarted = true;
#if ANDROID
        await LoadAndroidStartupAsync();
        _ = CheckForUpdatesAsync();
#else
        _ = CheckForUpdatesAsync();
        await RestoreAuthenticatedSessionAsync();
#endif
        _=ReportErrorsAsync();

        OnResume();
    }

#if ANDROID
    private async Task LoadAndroidStartupAsync()
    {
        var window = Windows.First();
        var poster = (AndroidStartupPage)window.Page;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var minimumPosterTime = Task.Delay(650);
        var loaded = false;
        eShop.ClientApp.ViewModels.CatalogViewModel catalog = null;
        await RestoreAuthenticatedSessionAsync(async () =>
        {
            try
            {
                var services = window.Handler.MauiContext.Services;
                catalog = services.GetRequiredService<eShop.ClientApp.ViewModels.CatalogViewModel>();
                var catalogTask = catalog.PreloadStartupAsync(deadline.Token);
                var mapTask = services.GetRequiredService<eShop.ClientApp.ViewModels.MapViewModel>().LoadStartupContextAsync();
                var currencyTask = services.GetRequiredService<eShop.ClientApp.Services.Shops.ICurrencySettingsService>()
                    .GetCurrencyDisplayAsync(deadline.Token);
                await Task.WhenAll(catalogTask, currencyTask).WaitAsync(deadline.Token);
                var currency = await currencyTask;
                CurrencyDisplayState.Current.Apply(currency, currency.PlatformCurrency);
                loaded = await catalogTask;
                await mapTask.WaitAsync(deadline.Token);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[StartupCatalog] {ex.GetType().Name}: {ex.Message}");
            }

            await minimumPosterTime;
            if (loaded && Windows.Contains(window))
            {
                poster.ShowCompleted();
                await Task.Delay(350);
            }

            if (Windows.Contains(window))
                window.Page = new AppShell(_navigationService);
            _mainPageReady.TrySetResult();
        }, deadline.Token);

        if (window.Page is AppShell shell)
            catalog?.ApplyCachedStaffRole(shell);
        if (!loaded)
            _feedback.Publish(FeedbackLevel.Error, "商品页数据加载未完成", "请打开商品列表重试。");
    }
#endif

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            if (Windows.FirstOrDefault()?.Page is { } page)
                await _updates.PresentAsync(page);
        }
        catch (Exception ex) { Debug.WriteLine($"[AppUpdate] {ex}"); }
    }

    private async void CaptureError(Exception ex,string source)
    {
        try{await _errors.AddAsync(ex,source);}catch{}
    }
    private async Task ReportErrorsAsync()
    {
        while(true)
        {
            try
            {
                if(!_settingsService.UseMocks&&_errors.Enabled)
                {
                    var report=await _errors.SnapshotAsync();
                    if(!string.IsNullOrWhiteSpace(report)&&await _appEnvironmentService.IdentityService.SendHeartbeatAsync(report))
                        await _errors.AcknowledgeAsync(report);
                }
            }
            catch{ /* Keep local entries for the next successful heartbeat. */ }
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
    }

    private async Task RestoreAuthenticatedSessionAsync(Func<Task> showMainPage = null,
        CancellationToken startupCancellation = default)
    {
        if (_settingsService.UseMocks)
        {
            if (showMainPage is not null) await showMainPage();
            // Mock mode represents a ready local debug session. Start at the
            // catalog just like a successfully restored guest session.
            _navigationService.SetAuthenticationState(true);
            if (Shell.Current is AppShell mockShell) await mockShell.ShowMainMapAsync();
            return;
        }

        var identity = _appEnvironmentService.IdentityService;
        _feedback.SetConnectionState(true, "正在恢复登录会话…");
        try
        {
            eShop.ClientApp.Models.User.UserInfo user;
            try
            {
                await identity.RefreshSessionAsync().WaitAsync(startupCancellation);
                user = await identity.GetUserInfoAsync().WaitAsync(startupCancellation);
            }
            finally
            {
                // A failed connection also returns to the normal app and its retry UI.
                if (showMainPage is not null) await showMainPage();
            }
            if (Shell.Current is AppShell shell) shell.ApplySession(user);
            else _navigationService.SetAuthenticationState(!user.IsGuestIdentity && !string.IsNullOrWhiteSpace(user.UserId));
            CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Send(
                CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default,
                new eShop.ClientApp.Messages.UserProfileUpdatedMessage(catalogAlreadyRefreshed: showMainPage is not null));
            if (identity.RequiresSignIn)
                _feedback.Publish(FeedbackLevel.Error, "登录已失效", "请重新登录。");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Session restore failed: {ex.GetType().Name}.");
            if (identity.RequiresSignIn)
            {
                _navigationService.SetAuthenticationState(false);
                _feedback.Publish(FeedbackLevel.Error, "登录已失效", "请重新登录。");
            }
            else _feedback.Publish(FeedbackLevel.Error, "暂时无法恢复会话", "请检查连接后重试。");
        }
        finally
        {
            _feedback.SetConnectionState(false);
        }
    }

    protected override void OnSleep()
    {
        SetStatusBar();
        RequestedThemeChanged -= App_RequestedThemeChanged;
    }

    protected override void OnResume()
    {
        SetStatusBar();
        RequestedThemeChanged += App_RequestedThemeChanged;
    }

    private void App_RequestedThemeChanged(object sender, AppThemeChangedEventArgs e)
    {
        Dispatcher.Dispatch(() => SetStatusBar());
    }

    private void SetStatusBar()
    {
        var nav = Windows[0].Page as NavigationPage;

        if (Current.RequestedTheme == AppTheme.Dark)
        {
            _theme?.SetStatusBarColor(Colors.Black, false);
            if (nav != null)
            {
                nav.BarBackgroundColor = Colors.Black;
                nav.BarTextColor = Colors.White;
            }
        }
        else
        {
            _theme?.SetStatusBarColor(Colors.White, true);
            if (nav != null)
            {
                nav.BarBackgroundColor = Colors.White;
                nav.BarTextColor = Colors.Black;
            }
        }
    }

    public static void HandleAppActions(AppAction appAction)
    {
        if (Current is not App app)
        {
            return;
        }

        app.Dispatcher.Dispatch(
            async () =>
            {
                if (appAction.Id.Equals(AppActions.ViewProfileAction.Id))
                {
#if ANDROID
                    await app._mainPageReady.Task;
#endif
                    await app._navigationService.NavigateToAsync("//Main/Profile");
                }
            });
    }
}
