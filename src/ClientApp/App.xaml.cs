using System.Diagnostics;
using System.Globalization;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Location;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.Services.Feedback;
using Location = eShop.ClientApp.Models.Location.Location;

namespace eShop.ClientApp;

public partial class App : Application
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly ILocationService _locationService;
    private readonly INavigationService _navigationService;
    private readonly ISettingsService _settingsService;
    private readonly ITheme _theme;
    private readonly IUserFeedbackService _feedback;
    private bool _reportStarted;
    private readonly eShop.ClientApp.Services.Updates.AppUpdateService _updates;
    private readonly eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore _errors;

    public App(
        ISettingsService settingsService, IAppEnvironmentService appEnvironmentService,
        INavigationService navigationService, ILocationService locationService,
        ITheme theme, IUserFeedbackService feedback,eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore errors,
        eShop.ClientApp.Services.Updates.AppUpdateService updates)
    {
        _settingsService = settingsService;
        _appEnvironmentService = appEnvironmentService;
        _navigationService = navigationService;
        _locationService = locationService;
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

        InitApp();


        Current.UserAppTheme = AppTheme.Light;
    }

    protected override Window CreateWindow(IActivationState activationState)
    {
        var shell = new AppShell(_navigationService);
        var window = new Window(shell);
#if WINDOWS
        // Closing login or registration dismisses authentication and returns to browsing.
        // Other pages retain the normal Windows close behavior.
        var returningToCatalog = false;
        async void OnClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
        {
            if (shell.CurrentPage is not (eShop.ClientApp.Views.LoginView or eShop.ClientApp.Views.RegistrationView)) return;

            args.Cancel = true;
            if (returningToCatalog) return;
            returningToCatalog = true;
            try
            {
                await shell.ShowMainMapAsync();
            }
            catch (Exception ex)
            {
                CaptureError(ex, "Window.CloseAuthentication");
            }
            finally
            {
                returningToCatalog = false;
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

        if (_reportStarted) return;
        _reportStarted = true;
        _ = CheckForUpdatesAsync();
        await RestoreAuthenticatedSessionAsync();
        _=ReportErrorsAsync();

        if (_settingsService.AllowGpsLocation && !_settingsService.UseFakeLocation)
        {
            await GetGpsLocation();
        }

        if (!_settingsService.UseMocks)
        {
            await SendCurrentLocation();
        }

        OnResume();
    }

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

    private async Task RestoreAuthenticatedSessionAsync()
    {
        if (_settingsService.UseMocks)
        {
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
            await identity.RefreshSessionAsync();
            var user = await identity.GetUserInfoAsync();
            if (Shell.Current is AppShell shell) shell.ApplySession(user);
            else _navigationService.SetAuthenticationState(!user.IsGuestIdentity && !string.IsNullOrWhiteSpace(user.UserId));
            CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Send(
                CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default,
                new eShop.ClientApp.Messages.UserProfileUpdatedMessage());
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

    private async Task GetGpsLocation()
    {
        try
        {
            var request = new GeolocationRequest(GeolocationAccuracy.High);
            var location = await Geolocation.GetLocationAsync(request, CancellationToken.None).ConfigureAwait(false);

            if (location != null)
            {
                _settingsService.Latitude = location.Latitude.ToString();
                _settingsService.Longitude = location.Longitude.ToString();
            }
        }
        catch (Exception ex)
        {
            if (ex is FeatureNotEnabledException || ex is FeatureNotEnabledException || ex is PermissionException)
            {
                _settingsService.AllowGpsLocation = false;
            }

            // Unable to get location
            Debug.WriteLine(ex);
        }
    }

    private async Task SendCurrentLocation()
    {
        var location = new Location
        {
            Latitude = double.Parse(_settingsService.Latitude, CultureInfo.InvariantCulture),
            Longitude = double.Parse(_settingsService.Longitude, CultureInfo.InvariantCulture)
        };

        await _locationService.UpdateUserLocation(location);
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
                    await app._navigationService.NavigateToAsync("//Main/Profile");
                }
            });
    }
}
