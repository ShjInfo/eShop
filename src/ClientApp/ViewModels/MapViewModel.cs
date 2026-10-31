using eShop.ClientApp.Services;
using eShop.ClientApp.ViewModels.Base;

#nullable enable

namespace eShop.ClientApp.ViewModels;

public partial class MapViewModel : ViewModelBase
{
    [ObservableProperty] private IEnumerable<Store> _stores = Array.Empty<Store>();

    [ObservableProperty] private Location? _defaultStoreLocation;

    [ObservableProperty] private Location? _mapCenter;

    [ObservableProperty] private Location? _currentLocation;

    [ObservableProperty] private bool _isShowingUser;

    [ObservableProperty] private bool _isLocating;

    public MapViewModel(INavigationService navigationService)
        : base(navigationService)
    {
    }

    public override Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    partial void OnStoresChanged(IEnumerable<Store> value) => UpdateMapCenter();

    partial void OnDefaultStoreLocationChanged(Location? value) => UpdateMapCenter();

    private void UpdateMapCenter()
    {
        MapCenter = Stores.FirstOrDefault()?.Location ?? DefaultStoreLocation;
    }

    [RelayCommand]
    private async Task LocateCurrentPositionAsync()
    {
        if (IsLocating)
        {
            return;
        }

        IsLocating = true;
        try
        {
            var permission = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (permission != PermissionStatus.Granted)
            {
                permission = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            }

            if (permission != PermissionStatus.Granted)
            {
                await Shell.Current.DisplayAlertAsync("定位", "请允许应用访问位置信息后重试。", "确定");
                return;
            }

            var location = await Geolocation.GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.High, TimeSpan.FromSeconds(10)));
            if (location is null)
            {
                await Shell.Current.DisplayAlertAsync("定位", "暂时无法获取当前位置，请检查设备定位服务。", "确定");
                return;
            }

            CurrentLocation = location;
            IsShowingUser = true;
            MapCenter = location;
        }
        catch (FeatureNotSupportedException)
        {
            await Shell.Current.DisplayAlertAsync("定位", "此设备不支持定位。", "确定");
        }
        catch (FeatureNotEnabledException)
        {
            await Shell.Current.DisplayAlertAsync("定位", "请先开启设备定位服务。", "确定");
        }
        catch (PermissionException)
        {
            await Shell.Current.DisplayAlertAsync("定位", "应用没有定位权限。", "确定");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Map] Unable to get current location: {ex}");
            await Shell.Current.DisplayAlertAsync("定位", "获取当前位置失败，请稍后重试。", "确定");
        }
        finally
        {
            IsLocating = false;
        }
    }
}

public record Store
{
    public required Location Location { get; init; }
    public string Address { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
}
