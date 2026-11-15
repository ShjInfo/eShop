using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.ViewModels.Base;
using Microsoft.Extensions.Logging;

#nullable enable

namespace eShop.ClientApp.ViewModels;

public partial class MapViewModel : ViewModelBase
{
    private const double FallbackLatitude = 30.2502;
    private const double FallbackLongitude = 120.1629;
    private const int PageSize = 20;

    private readonly INearbyShopService? _nearby;
    private readonly IIdentityService? _identity;
    private readonly QuotaService? _quota;
    private readonly ILogger<MapViewModel>? _logger;
    private readonly IFeaturedProductService? _featured;
    private readonly Dictionary<QueryKey, (DateTimeOffset At, NearbyShopPage Page)> _cache = new();
    private readonly record struct QueryKey(string User, int LatitudeCell, int LongitudeCell, int Radius, NearbySort Sort, int Skip);
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _idleCts;
    private CancellationTokenSource? _locationCts;
    private QueryKey? _activeKey;
    private DateTimeOffset _lastRequest;
    private DateTimeOffset _lastLocation;
    private string? _account;
    private DateTimeOffset _nearbyPausedUntil;
    private bool _visible = true;
    private int _visibilityVersion;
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
    [ObservableProperty] private string _quotaHint = "";

    public MapViewModel(INavigationService navigationService, INearbyShopService? nearby = null,
        IIdentityService? identity = null, QuotaService? quota = null, ILogger<MapViewModel>? logger = null,
        IFeaturedProductService? featured = null)
        : base(navigationService)
    {
        _nearby = nearby;
        _identity = identity;
        _quota = quota;
        _logger = logger;
        _featured = featured;
    }

    public IReadOnlyList<int> RadiusOptions { get; } = [1000, 2000, 3000, 5000];

    public IReadOnlyList<NearbySort> SortOptions { get; } = [NearbySort.Distance, NearbySort.Rating];

    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasQuota => QuotaHint.Length > 0;

    public bool HasShops => NearbyShops.Count > 0;
    public bool HasMore => NearbyShops.Count > 0 && NearbyShops.Count < Total;

    public event EventHandler? ManualRegionRequested;

    public override Task InitializeAsync() => LoadNearbyAsync();

    partial void OnStoresChanged(IEnumerable<Store> value)
    {
        if (_queryCenter is null) UpdateMapCenter();
    }

    partial void OnDefaultStoreLocationChanged(Location? value) => UpdateMapCenter();

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnQuotaHintChanged(string value) => OnPropertyChanged(nameof(HasQuota));

    partial void OnNearbyShopsChanged(IReadOnlyList<NearbyShop> value)
    {
        OnPropertyChanged(nameof(HasShops));
        OnPropertyChanged(nameof(HasMore));
    }

    partial void OnTotalChanged(int value) => OnPropertyChanged(nameof(HasMore));

    private void UpdateMapCenter()
        => MapCenter = Stores.FirstOrDefault()?.Location ?? DefaultStoreLocation;

    [RelayCommand]
    private Task LoadNearbyAsync() => QueryAsync(false);

    [RelayCommand]
    private Task LoadMoreAsync() => IsLoading || !HasMore
        ? Task.CompletedTask : QueryAsync(true);

    public void PageCreated() => _logger?.LogInformation("NearbyMap {Metric}", "page_created");

    public void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        _visibilityVersion++;
        if (visible) return;
        _loadCts?.Cancel();
        _idleCts?.Cancel();
        _locationCts?.Cancel();
        CloseFeatured();
        IsLoading = false;
        QuotaHint = "";
    }

    public async Task CameraIdleAsync(double latitude, double longitude)
    {
        if (!_visible) return;
        _idleCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _idleCts = cts;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cts.Token);
            var center = new Location(latitude, longitude);
            if (_selectedCameraCenter is { } selected &&
                Location.CalculateDistance(selected, center, DistanceUnits.Kilometers) < 0.05)
                return;
            _selectedCameraCenter = null;
            if (_queryCenter is { } previous && Location.CalculateDistance(previous, center, DistanceUnits.Kilometers) < 0.05)
                return;
            _queryCenter = center;
            await LoadNearbyAsync();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_idleCts, cts)) _idleCts = null; }
    }

    private async Task QueryAsync(bool append, bool explicitRetry = false)
    {
        if (!_visible) return;
        if (_nearby is null)
        {
            Error = "附近店铺服务未配置。";
            return;
        }

        var visibility = _visibilityVersion;
        var center = _queryCenter ?? CurrentLocation ?? MapCenter ?? new Location(FallbackLatitude, FallbackLongitude);
        var radius = RadiusMeters;
        var sort = SortMode;
        var user = _identity is null ? "" : (await _identity.GetUserInfoAsync()).UserId ?? "";
        if (!_visible || visibility != _visibilityVersion || radius != RadiusMeters || sort != SortMode ||
            (_queryCenter is not null && !ReferenceEquals(_queryCenter, center))) return;
        if (_account != user)
        {
            _account = user;
            _nearbyPausedUntil = default;
            _cache.Clear();
            NearbyShops = [];
            Stores = [];
            SelectedShop = null;
            Total = 0;
            append = false;
        }
        var paused = _nearbyPausedUntil > DateTimeOffset.UtcNow;
        if (paused && !explicitRetry)
        {
            QuotaHint = "";
            Error = QuotaService.UpgradeMessage;
            return;
        }

        var skip = append ? NearbyShops.Count : 0;
        var key = new QueryKey(user, (int)Math.Round(center.Latitude * 1000), (int)Math.Round(center.Longitude * 1000), radius, sort, skip);
        if (_activeKey == key && _loadCts is { IsCancellationRequested: false }) return;
        _loadCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _loadCts = cts;
        _activeKey = key;
        _queryCenter = center;
        MapCenter ??= center;
        IsLoading = true;
        Error = null;
        try
        {
            if (!_cache.TryGetValue(key, out var cached) || DateTimeOffset.UtcNow - cached.At >= TimeSpan.FromSeconds(60) || paused)
            {
                var wait = TimeSpan.FromSeconds(2) - (DateTimeOffset.UtcNow - _lastRequest);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, cts.Token);
                _lastRequest = DateTimeOffset.UtcNow;
                _logger?.LogInformation("NearbyMap {Metric}", "nearby_request");
                var page = await _nearby.GetNearbyAsync(center.Latitude, center.Longitude, radius,
                    null, sort, PageSize, skip, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                _nearbyPausedUntil = default;
                if (_cache.Count >= 32) _cache.Clear();
                cached = (DateTimeOffset.UtcNow, page);
                _cache[key] = cached;
            }
            else _logger?.LogInformation("NearbyMap {Metric}", "cache_hit");
            Total = cached.Page.Total;
            var items = cached.Page.Items ?? [];
            NearbyShops = append ? NearbyShops.Concat(items).DistinctBy(shop => shop.Id).ToArray() : items;
            ApplySort();
        }
        catch (OperationCanceledException)
        {
        }
        catch (QuotaExceededException error) when (!cts.IsCancellationRequested)
        {
            _nearbyPausedUntil = error.Reset;
            QuotaHint = "";
            Error = error.Message;
        }
        catch (Exception error)
        {
            if (!cts.IsCancellationRequested) Error = error.Message;
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                _activeKey = null;
                IsLoading = false;
                if (_visible && _quota is not null && _nearbyPausedUntil <= DateTimeOffset.UtcNow)
                {
                    var hint = await _quota.LabelAsync("nearby");
                    if (_visible && visibility == _visibilityVersion && _loadCts is null) QuotaHint = hint;
                }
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
        if (Total > NearbyShops.Count) _ = LoadNearbyAsync();
    }

    [RelayCommand]
    private void SelectShop(NearbyShop? shop) => SelectedShop = shop;

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (!IsLoading)
        {
            _logger?.LogInformation("NearbyMap {Metric}", "retry");
            await QueryAsync(false, explicitRetry: true);
        }
    }

    [RelayCommand]
    private void ChooseRegionManually() => ManualRegionRequested?.Invoke(this, EventArgs.Empty);

    public void SetCenter(double latitude, double longitude)
    {
        _selectedCameraCenter = null;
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
        ShopId = shop.Id,
        Location = new Location(shop.Latitude, shop.Longitude),
        Address = shop.Address,
        Description = $"{shop.Name} · {shop.DistanceMeters} 米"
    };

    [RelayCommand]
    private async Task LocateCurrentPositionAsync()
    {
        if (!_visible || IsLocating || DateTimeOffset.UtcNow - _lastLocation < TimeSpan.FromSeconds(30))
        {
            return;
        }

        IsLocating = true;
        _lastLocation = DateTimeOffset.UtcNow;
        using var cts = new CancellationTokenSource();
        _locationCts = cts;
        _logger?.LogInformation("NearbyMap {Metric}", "location_request");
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

            if (cts.IsCancellationRequested) return;
            var location = await Geolocation.GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.High, TimeSpan.FromSeconds(10)), cts.Token);
            if (location is null)
            {
                Error = "暂时无法获取当前位置，可手动选择区域后继续。";
                return;
            }

            if (cts.IsCancellationRequested ||
                CurrentLocation is { } previous && Location.CalculateDistance(previous, location, DistanceUnits.Kilometers) < 0.05)
                return;
            CurrentLocation = location;
            _selectedCameraCenter = null;
            _queryCenter = location;
            IsShowingUser = true;
            MapCenter = location;
            await LoadNearbyAsync();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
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
            _locationCts = null;
            IsLocating = false;
        }
    }
}

public record Store
{
    public int ShopId { get; init; }
    public required Location Location { get; init; }
    public string Address { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
}
