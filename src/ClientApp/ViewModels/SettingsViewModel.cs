using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Location;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;
using Location = eShop.ClientApp.Models.Location.Location;

namespace eShop.ClientApp.ViewModels;

public class SettingsViewModel : ViewModelBase
{
    //Needed if using Android Emulator Locally. See https://learn.microsoft.com/en-us/dotnet/maui/data-cloud/local-web-services?view=net-maui-8.0#android
    private static string _baseAddress = DeviceInfo.Platform == DevicePlatform.Android ? "10.0.2.2" : "localhost";
    
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly ILocationService _locationService;
    private readonly ISettingsService _settingsService;
    private bool _allowGpsLocation;
    private string _gatewayBasketEndpoint;
    private string _gatewayCatalogEndpoint;
    private string _gatewayOrdersEndpoint;
    private string _gpsWarningMessage;
    private string _identityEndpoint;
    private double _latitude;
    private double _longitude;
    private string _mapPrivacyConsentStatus = string.Empty;
    private CatalogBackgroundOption _selectedCatalogBackground;
    private CurrencyOption _selectedCurrency;
    private LanguageRegionOption _selectedLanguageRegion;

    private bool _useAzureServices;
    private bool _useFakeLocation;

    public SettingsViewModel(
        ILocationService locationService, IAppEnvironmentService appEnvironmentService,
        INavigationService navigationService, ISettingsService settingsService)
        : base(navigationService)
    {
        _settingsService = settingsService;
        _locationService = locationService;
        _appEnvironmentService = appEnvironmentService;

        CatalogBackgroundOptions =
        [
            new("跟随系统", CatalogAppearance.SystemColorValue),
            new("白色", "#FFFFFF"),
            new("浅灰", "#F3F4F6"),
            new("浅蓝", "#EAF4FF"),
            new("浅绿", "#EAF8F0")
        ];
        _selectedCatalogBackground = CatalogBackgroundOptions.FirstOrDefault(
            option => string.Equals(
                option.Value,
                _settingsService.CatalogBackgroundColor,
                StringComparison.OrdinalIgnoreCase)) ?? CatalogBackgroundOptions[0];

        CurrencyOptions =
        [
            new("人民币 (¥)", "CNY", "¥"),
            new("美元 ($)", "USD", "$"),
            new("欧元 (€)", "EUR", "€"),
            new("日元 (¥)", "JPY", "¥")
        ];
        _selectedCurrency = CurrencyOptions.FirstOrDefault(
            option => string.Equals(option.Code, _settingsService.CurrencyCode, StringComparison.OrdinalIgnoreCase))
            ?? CurrencyOptions[0];

        LanguageRegionOptions =
        [
            new("跟随设备语言", LanguageRegionAppearance.SystemCode),
            new("中文（中国大陆）", "zh-CN"),
            new("中文（台湾）", "zh-TW"),
            new("English (United States)", "en-US"),
            new("日本語（日本）", "ja-JP")
        ];
        _selectedLanguageRegion = LanguageRegionOptions.FirstOrDefault(
            option => string.Equals(
                option.Code,
                LanguageRegionAppearance.Normalize(_settingsService.LanguageRegionCode),
                StringComparison.OrdinalIgnoreCase)) ?? LanguageRegionOptions[0];

        _useAzureServices = !_settingsService.UseMocks;
        _identityEndpoint = _settingsService.IdentityEndpointBase;
        _latitude = double.Parse(_settingsService.Latitude, CultureInfo.InvariantCulture);
        _longitude = double.Parse(_settingsService.Longitude, CultureInfo.InvariantCulture);
        _useFakeLocation = _settingsService.UseFakeLocation;
        _allowGpsLocation = _settingsService.AllowGpsLocation;
        _gpsWarningMessage = string.Empty;
        _mapPrivacyConsentStatus = GetInitialMapConsentStatus();

        IdentityEndpoint =
            !string.IsNullOrEmpty(_settingsService.IdentityEndpointBase)
                ? _settingsService.IdentityEndpointBase
                : $"https://{_baseAddress}:5243";

        GatewayCatalogEndpoint =
            !string.IsNullOrEmpty(_settingsService.GatewayCatalogEndpointBase)
                ? _settingsService.GatewayCatalogEndpointBase
                : $"http://{_baseAddress}:11632";

        GatewayBasketEndpoint =
            !string.IsNullOrEmpty(_settingsService.GatewayBasketEndpointBase)
                ? _settingsService.GatewayBasketEndpointBase
                : $"http://{_baseAddress}:5221";

        GatewayOrdersEndpoint =
            !string.IsNullOrEmpty(_settingsService.GatewayOrdersEndpointBase)
                ? _settingsService.GatewayOrdersEndpointBase
                : $"http://{_baseAddress}:11632";

        ToggleMockServicesCommand = new RelayCommand(ToggleMockServices);

        ToggleFakeLocationCommand = new RelayCommand(ToggleFakeLocation);

        ToggleSendLocationCommand = new AsyncRelayCommand(ToggleSendLocationAsync);

        ToggleAllowGpsLocationCommand = new RelayCommand(ToggleAllowGpsLocation);

        RevokeMapPrivacyConsentCommand = new RelayCommand(RevokeMapPrivacyConsent);

        UseAzureServices = !_settingsService.UseMocks;
    }

    public string TitleUseAzureServices => "Use Microservices/Containers from eShop";

    public IReadOnlyList<CatalogBackgroundOption> CatalogBackgroundOptions { get; }

    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; }

    public IReadOnlyList<LanguageRegionOption> LanguageRegionOptions { get; }

    public LanguageRegionOption SelectedLanguageRegion
    {
        get => _selectedLanguageRegion;
        set
        {
            if (value is null || !SetProperty(ref _selectedLanguageRegion, value))
            {
                return;
            }

            _settingsService.LanguageRegionCode = value.Code;
            LanguageRegionAppearance.Apply(value.Code);
        }
    }

    public CatalogBackgroundOption SelectedCatalogBackground
    {
        get => _selectedCatalogBackground;
        set
        {
            if (value is null || !SetProperty(ref _selectedCatalogBackground, value))
            {
                return;
            }

            _settingsService.CatalogBackgroundColor = value.Value;
            CatalogAppearance.Apply(value.Value);
        }
    }

    public CurrencyOption SelectedCurrency
    {
        get => _selectedCurrency;
        set
        {
            if (value is null || !SetProperty(ref _selectedCurrency, value))
            {
                return;
            }

            _settingsService.CurrencyCode = value.Code;
            CurrencyAppearance.Apply(value.Code);
        }
    }

    public string DescriptionUseAzureServices => !UseAzureServices
        ? "Currently using mock services that are simulated objects that mimic the behavior of real services using a controlled approach. Toggle on to configure the use of microserivces/containers."
        : "When enabling the use of microservices/containers, the app will attempt to use real services deployed as Docker/Kubernetes containers at the specified base endpoint, which will must be reachable through the network.";

    public bool UseAzureServices
    {
        get => _useAzureServices;
        set
        {
            SetProperty(ref _useAzureServices, value);
            UpdateUseAzureServices();
        }
    }

    public string TitleUseFakeLocation => !UseFakeLocation
        ? "Use Real Location"
        : "Use Fake Location";

    public string DescriptionUseFakeLocation => !UseFakeLocation
        ? "When enabling location, the app will attempt to use the location from the device."
        : "Fake Location data is added for marketing campaign testing.";

    public bool UseFakeLocation
    {
        get => _useFakeLocation;
        set
        {
            SetProperty(ref _useFakeLocation, value);
            UpdateFakeLocation();
        }
    }

    public string TitleAllowGpsLocation => !AllowGpsLocation
        ? "GPS Location Disabled"
        : "GPS Location Enabled";

    public string DescriptionAllowGpsLocation => !AllowGpsLocation
        ? "When disabling location, you won't receive location campaigns based upon your location."
        : "When enabling location, you'll receive location campaigns based upon your location.";

    public string GpsWarningMessage
    {
        get => _gpsWarningMessage;
        set => SetProperty(ref _gpsWarningMessage, value);
    }

    public string IdentityEndpoint
    {
        get => _identityEndpoint;
        set
        {
            SetProperty(ref _identityEndpoint, value);
            if (!string.IsNullOrEmpty(value))
            {
                UpdateIdentityEndpoint();
            }
        }
    }

    public string GatewayCatalogEndpoint
    {
        get => _gatewayCatalogEndpoint;
        set
        {
            SetProperty(ref _gatewayCatalogEndpoint, value);
            if (!string.IsNullOrEmpty(value))
            {
                UpdateGatewayShoppingEndpoint();
            }
        }
    }

    public string GatewayOrdersEndpoint
    {
        get => _gatewayOrdersEndpoint;
        set
        {
            SetProperty(ref _gatewayOrdersEndpoint, value);
            if (!string.IsNullOrEmpty(value))
            {
                UpdateGatewayOrdersEndpoint();
            }
        }
    }

    public string GatewayBasketEndpoint
    {
        get => _gatewayBasketEndpoint;
        set
        {
            SetProperty(ref _gatewayBasketEndpoint, value);
            if (!string.IsNullOrEmpty(value))
            {
                UpdateGatewayBasketEndpoint();
            }
        }
    }

    public double Latitude
    {
        get => _latitude;
        set
        {
            SetProperty(ref _latitude, value);
            UpdateLatitude();
        }
    }

    public double Longitude
    {
        get => _longitude;
        set
        {
            SetProperty(ref _longitude, value);
            UpdateLongitude();
        }
    }

    public bool AllowGpsLocation
    {
        get => _allowGpsLocation;
        set => SetProperty(ref _allowGpsLocation, value);
    }

    public ICommand ToggleMockServicesCommand { get; }

    public ICommand ToggleFakeLocationCommand { get; }

    public ICommand ToggleSendLocationCommand { get; }

    public ICommand ToggleAllowGpsLocationCommand { get; }

    public ICommand RevokeMapPrivacyConsentCommand { get; }

    /// <summary>
    /// 是否显示「撤回地图隐私授权」入口。
    ///
    /// XAML 不支持预处理指令，因此该属性在所有构建下都存在，仅取值不同：
    /// 只有 Android + 高德分支为 true。其余情形（Google 分支、iOS、Windows）返回 false，
    /// 按钮自然隐藏，且不会引用仅存在于 MAP_AMAP 下的 MapPrivacyConsent 类型。
    /// </summary>
    public bool IsMapPrivacyConsentAvailable =>
#if ANDROID && MAP_AMAP
        true;
#else
        false;
#endif

    public string TitleMapPrivacyConsent => "Map Privacy Authorization";

    public string DescriptionMapPrivacyConsent => IsMapPrivacyConsentAvailable
        ? "Revoking will stop the Amap SDK from collecting location and device information. " +
          "The map will no longer load until you consent again."
        : string.Empty;

    /// <summary>
    /// 撤回结果反馈。撤回成功后置为提示文案，页面重新进入时刷新。
    /// </summary>
    public string MapPrivacyConsentStatus
    {
        get => _mapPrivacyConsentStatus;
        set => SetProperty(ref _mapPrivacyConsentStatus, value);
    }

    protected override async void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName == nameof(AllowGpsLocation))
        {
            await UpdateAllowGpsLocation();
        }
    }

    private void ToggleMockServices()
    {
        _appEnvironmentService.UpdateDependencies(!UseAzureServices);

        OnPropertyChanged(nameof(TitleUseAzureServices));
        OnPropertyChanged(nameof(DescriptionUseAzureServices));
    }

    private void ToggleFakeLocation()
    {
        _appEnvironmentService.UpdateDependencies(!UseAzureServices);
        OnPropertyChanged(nameof(TitleUseFakeLocation));
        OnPropertyChanged(nameof(DescriptionUseFakeLocation));
    }

    private async Task ToggleSendLocationAsync()
    {
        if (!_settingsService.UseMocks)
        {
            var locationRequest = new Location {Latitude = _latitude, Longitude = _longitude};

            await _locationService.UpdateUserLocation(locationRequest);
        }
    }

    private void ToggleAllowGpsLocation()
    {
        OnPropertyChanged(nameof(TitleAllowGpsLocation));
        OnPropertyChanged(nameof(DescriptionAllowGpsLocation));
    }

    /// <summary>
    /// 撤回对高德地图 SDK 的隐私授权。
    ///
    /// 对应《个人信息保护法》第十五条：个人有权撤回同意，且撤回不影响撤回前基于同意
    /// 已进行的处理。撤回后清除本地同意记录，下次进入地图页会重新走隐私同意流程。
    ///
    /// 二次确认是必要的：撤回会导致地图功能立即不可用，避免误触。
    /// </summary>
    private async void RevokeMapPrivacyConsent()
    {
#if ANDROID && MAP_AMAP
        if (!EShop.Maui.Amap.MapPrivacyConsent.HasConsented)
        {
            MapPrivacyConsentStatus = "You have not granted map privacy authorization yet.";
            return;
        }

        var confirmed = await Application.Current!.Windows[0].Page!.DisplayAlertAsync(
            "Revoke map authorization?",
            "The map will no longer load until you consent again. " +
            "This does not affect information already processed before revocation.",
            "Revoke",
            "Cancel").ConfigureAwait(true);

        if (!confirmed)
        {
            return;
        }

        EShop.Maui.Amap.MapPrivacyConsent.RevokeConsent();

        // 同时关闭定位开关：授权已撤回，不应继续保留定位意图，
        // 否则设置页显示的状态与实际授权状态会不一致。
        if (_allowGpsLocation)
        {
            _allowGpsLocation = false;
            _settingsService.AllowGpsLocation = false;
            OnPropertyChanged(nameof(AllowGpsLocation));
            OnPropertyChanged(nameof(TitleAllowGpsLocation));
            OnPropertyChanged(nameof(DescriptionAllowGpsLocation));
        }

        MapPrivacyConsentStatus = "Map privacy authorization revoked.";
#else
        await Task.CompletedTask.ConfigureAwait(false);
#endif
    }

    private void UpdateUseAzureServices()
    {
        // Save use mocks services to local storage
        _settingsService.UseMocks = !UseAzureServices;
    }

    private void UpdateIdentityEndpoint()
    {
        // Update remote endpoint (save to local storage)
        _settingsService.IdentityEndpointBase = _identityEndpoint;
    }

    private void UpdateGatewayShoppingEndpoint()
    {
        _settingsService.GatewayCatalogEndpointBase = _gatewayCatalogEndpoint;
    }
    
    private void UpdateGatewayOrdersEndpoint()
    {
        _settingsService.GatewayOrdersEndpointBase = _gatewayOrdersEndpoint;
    }
    
    private void UpdateGatewayBasketEndpoint()
    {
        _settingsService.GatewayBasketEndpointBase = _gatewayBasketEndpoint;
    }

    private void UpdateFakeLocation()
    {
        _settingsService.UseFakeLocation = _useFakeLocation;
    }

    /// <summary>
    /// 初始状态文案。刻意区分「从未授权」与「已授权」，让用户在撤回前就能看清当前状态，
    /// 而不是点了按钮才知道原来没授权过。
    /// </summary>
    private static string GetInitialMapConsentStatus() =>
#if ANDROID && MAP_AMAP
        EShop.Maui.Amap.MapPrivacyConsent.HasConsented
            ? "Current status: authorized."
            : "Current status: not authorized.";
#else
        string.Empty;
#endif

    private void UpdateLatitude()
    {
        // Update fake latitude (save to local storage)
        _settingsService.Latitude = _latitude.ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateLongitude()
    {
        // Update fake longitude (save to local storage)
        _settingsService.Longitude = _longitude.ToString(CultureInfo.InvariantCulture);
    }

    private async Task UpdateAllowGpsLocation()
    {
        if (_allowGpsLocation)
        {
            bool hasWhenInUseLocationPermissions;
            bool hasBackgroundLocationPermissions;

            if (await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() != PermissionStatus.Granted)
            {
                hasWhenInUseLocationPermissions = await Permissions.RequestAsync<Permissions.LocationWhenInUse>() ==
                                                  PermissionStatus.Granted;
            }
            else
            {
                hasWhenInUseLocationPermissions = true;
            }

            if (await Permissions.CheckStatusAsync<Permissions.LocationAlways>() != PermissionStatus.Granted)
            {
                hasBackgroundLocationPermissions = await Permissions.RequestAsync<Permissions.LocationAlways>() ==
                                                   PermissionStatus.Granted;
            }
            else
            {
                hasBackgroundLocationPermissions = true;
            }


            if (!hasWhenInUseLocationPermissions || !hasBackgroundLocationPermissions)
            {
                _allowGpsLocation = false;
                GpsWarningMessage = "Enable the GPS sensor on your device";
            }
            else
            {
                _settingsService.AllowGpsLocation = _allowGpsLocation;
                GpsWarningMessage = string.Empty;
            }
        }
        else
        {
            _settingsService.AllowGpsLocation = _allowGpsLocation;
        }
    }
}
