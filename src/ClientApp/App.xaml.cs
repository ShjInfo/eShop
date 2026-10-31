using System.Diagnostics;
using System.Globalization;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Location;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Theme;
using Location = eShop.ClientApp.Models.Location.Location;

namespace eShop.ClientApp;

public partial class App : Application
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly ILocationService _locationService;
    private readonly INavigationService _navigationService;
    private readonly ISettingsService _settingsService;
    private readonly ITheme _theme;

    public App(
        ISettingsService settingsService, IAppEnvironmentService appEnvironmentService,
        INavigationService navigationService, ILocationService locationService,
        ITheme theme)
    {
        _settingsService = settingsService;
        _appEnvironmentService = appEnvironmentService;
        _navigationService = navigationService;
        _locationService = locationService;
        _theme = theme;

        InitializeComponent();

        InitApp();


        Current.UserAppTheme = AppTheme.Light;
    }

    protected override Window CreateWindow(IActivationState activationState)
    {
        return new Window(new AppShell(_navigationService));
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

        await RestoreAuthenticatedSessionAsync();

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

    private async Task RestoreAuthenticatedSessionAsync()
    {
        if (_settingsService.UseMocks)
        {
            // Mock mode represents a ready local debug session. Start at the
            // catalog just like a successfully restored guest session.
            _navigationService.SetAuthenticationState(true);
            if (Shell.Current is AppShell mockShell) await mockShell.ShowMainCatalogAsync();
            return;
        }

        try
        {
            var token = await _appEnvironmentService.IdentityService.GetAuthTokenAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(token)) return;

            var user = await _appEnvironmentService.IdentityService.GetUserInfoAsync().ConfigureAwait(false);
            // A newly issued guest token is also a valid startup session: it
            // lets the catalog open immediately while keeping login available.
            if (!user.IsGuest && !string.IsNullOrWhiteSpace(user.UserId))
                _navigationService.SetAuthenticationState(true);
            if (Shell.Current is AppShell shell)
                await shell.ShowMainCatalogAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Silent session restore failed: {ex.Message}");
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
