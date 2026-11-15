using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

#nullable enable

namespace eShop.ClientApp.ViewModels;

public partial class MapViewModel : ViewModelBase
{
    private const double FallbackLatitude = 30.2502;
    private const double FallbackLongitude = 120.1629;
    private const int PageSize = 20;

    private readonly INearbyShopService? _nearby;
    private CancellationTokenSource? _loadCts;
    private Location? _queryCenter;

    [ObservableProperty] private IReadOnlyList<NearbyShop> _nearbyShops = Array.Empty<NearbyShop>();

    [ObservableProperty] private IEnumerable<Store> _stores = Array.Empty<Store>();

    [ObservableProperty] private Location? _defaultStoreLocation;

    [ObservableProperty] private Location? _mapCenter;

    [ObservableProperty] private Location? _currentLocation;

    [ObservableProperty] private bool _isShowingUser;

    [ObservableProperty] private bool _isLocating;

    [ObservableProperty] private bool _isLoading;

    [ObservableProperty] private string? _error;

    [ObservableProperty] private int _radiusMeters = 3000;

    [ObservableProperty] private NearbySort _sortMode = NearbySort.Distance;

    [ObservableProperty] private NearbyShop? _selectedShop;

    [ObservableProperty] private int _total;

    public MapViewModel(INavigationService navigationService, INearbyShopService? nearby = null)
        : base(navigationService)
    {
        _nearby = nearby;
    }

    public IReadOnlyList<int> RadiusOptions { get; } = [1000, 2000, 3000, 5000];

    public IReadOnlyList<NearbySort> SortOptions { get; } = [NearbySort.Distance, NearbySort.Rating];

    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public bool HasShops => NearbyShops.Count > 0;

    public event EventHandler? ManualRegionRequested;

    public override Task InitializeAsync() => LoadNearbyAsync();

    partial void OnStoresChanged(IEnumerable<Store> value) => UpdateMapCenter();

    partial void OnDefaultStoreLocationChanged(Location? value) => UpdateMapCenter();

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));

    partial void OnNearbyShopsChanged(IReadOnlyList<NearbyShop> value) => OnPropertyChanged(nameof(HasShops));

    private void UpdateMapCenter()
        => MapCenter = Stores.FirstOrDefault()?.Location ?? DefaultStoreLocation;

    [RelayCommand]
    private async Task LoadNearbyAsync()
    {
        if (_nearby is null)
        {
            Error = "附近店铺服务未配置。";
            return;
        }

        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        IsLoading = true;
        Error = null;
        try
        {
            var center = _queryCenter ?? CurrentLocation ?? MapCenter
                ?? new Location(FallbackLatitude, FallbackLongitude);
            _queryCenter = center;

            var page = await _nearby.GetNearbyAsync(center.Latitude, center.Longitude, RadiusMeters,
                null, SortMode, PageSize, 0, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            Total = page.Total;
            NearbyShops = page.Items ?? Array.Empty<NearbyShop>();
            ApplySort();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (!cts.IsCancellationRequested)
            {
                Error = error.Message;
            }
        }
        finally
        {
            if (!cts.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    private async Task SetRadiusAsync(int radiusMeters)
    {
        if (radiusMeters == RadiusMeters || !RadiusOptions.Contains(radiusMeters))
        {
            return;
        }

        RadiusMeters = radiusMeters;
        await LoadNearbyAsync();
    }

    [RelayCommand]
    private void SetSort(NearbySort sort)
    {
        if (sort == SortMode)
        {
            return;
        }

        SortMode = sort;
        ApplySort();
    }

    [RelayCommand]
    private void SelectShop(NearbyShop? shop) => SelectedShop = shop;

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (!IsLoading)
        {
            await LoadNearbyAsync();
        }
    }

    [RelayCommand]
    private void ChooseRegionManually() => ManualRegionRequested?.Invoke(this, EventArgs.Empty);

    public void SetCenter(double latitude, double longitude)
    {
        _queryCenter = new Location(latitude, longitude);
        CurrentLocation = null;
        MapCenter = _queryCenter;
        _ = LoadNearbyAsync();
    }

    private void ApplySort()
    {
        if (NearbyShops.Count == 0)
        {
            Stores = Array.Empty<Store>();
            return;
        }

        var ordered = SortMode == NearbySort.Rating
            ? NearbyShops.OrderByDescending(shop => shop.Rating)
                .ThenBy(shop => shop.DistanceMeters).ThenBy(shop => shop.Id)
            : NearbyShops.OrderBy(shop => shop.DistanceMeters).ThenBy(shop => shop.Id);

        NearbyShops = ordered.ToArray();
        Stores = NearbyShops.Select(ToStore).ToArray();

        if (SelectedShop is { } selected && NearbyShops.All(shop => shop.Id != selected.Id))
        {
            SelectedShop = null;
        }
    }

    private static Store ToStore(NearbyShop shop) => new()
    {
        Location = new Location(shop.Latitude, shop.Longitude),
        Address = shop.Address,
        Description = $"{shop.Name} · {shop.DistanceMeters} 米"
    };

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
                Error = "未获得定位权限，可手动选择区域后继续。";
                ManualRegionRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            var location = await Geolocation.GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.High, TimeSpan.FromSeconds(10)));
            if (location is null)
            {
                Error = "暂时无法获取当前位置，可手动选择区域后继续。";
                return;
            }

            CurrentLocation = location;
            _queryCenter = location;
            IsShowingUser = true;
            MapCenter = location;
            await LoadNearbyAsync();
        }
        catch (FeatureNotSupportedException)
        {
            Error = "此设备不支持定位，可手动选择区域。";
        }
        catch (FeatureNotEnabledException)
        {
            Error = "请先开启设备定位服务，或手动选择区域。";
        }
        catch (PermissionException)
        {
            Error = "应用没有定位权限，可手动选择区域。";
            ManualRegionRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Map] Unable to get current location: {ex}");
            Error = "获取当前位置失败，请稍后重试或手动选择区域。";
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
