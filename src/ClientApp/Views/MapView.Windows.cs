#if WINDOWS
#nullable enable
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EShop.Maui.Amap;

namespace eShop.ClientApp.Views;

public partial class MapView
{
    private WebView? _windowsMap;
    private View? _windowsFallback;
    private Uri? _windowsMapSource;
    private bool _windowsReady;
    private bool _windowsVisible;
    private bool _windowsStartupLocationAttempted;

    private View CreateWindowsMap(string url)
    {
        var root = new Grid();
        _windowsFallback = CreateWindowsContent();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var source) || source.Scheme is not ("http" or "https"))
        {
            root.Add(_windowsFallback);
            return root;
        }

        var mapSource=new UriBuilder(source);
        var mapQuery=System.Web.HttpUtility.ParseQueryString(mapSource.Query);
        mapQuery["clientMapVersion"]=typeof(MapView).Assembly.ManifestModule.ModuleVersionId.ToString("N");
        mapQuery["load"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        mapSource.Query=mapQuery.ToString();
        _windowsMapSource = mapSource.Uri;
        _windowsMap = new WebView();
        _windowsMap.Navigating += OnWindowsMapNavigating;
        _windowsMap.Navigated += OnWindowsMapNavigated;
        root.Add(_windowsMap);
        root.Add(_windowsFallback);
        return root;
    }

    private void SubscribeWindowsMap()
    {
        _windowsVisible = true;
        if (_windowsMap is null) return;
        _viewModel.PropertyChanged += OnWindowsMapChanged;
        if (_windowsMap.Source is null)
            _windowsMap.Source = _windowsMapSource!.AbsoluteUri;
        if (_windowsReady) _ = SyncWindowsMapAsync();
    }

    private void UnsubscribeWindowsMap()
    {
        _windowsVisible = false;
        _viewModel.PropertyChanged -= OnWindowsMapChanged;
        _viewModel.ClearShopCommand.Execute(null);
    }

    private void OnWindowsMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_windowsReady || e.PropertyName is not (
            nameof(MapViewModel.NearbyShops) or nameof(MapViewModel.SelectedShop) or
            nameof(MapViewModel.FeaturedOpen) or nameof(MapViewModel.FeaturedStatus) or nameof(MapViewModel.FeaturedRows)
            or nameof(MapViewModel.MapCenter) or nameof(MapViewModel.QuotaHint) or nameof(MapViewModel.MapNotice)
            or nameof(MapViewModel.HasMore) or nameof(MapViewModel.RadiusMeters) or nameof(MapViewModel.Stores)
            or nameof(MapViewModel.Scene) or nameof(MapViewModel.SceneStatus) or nameof(MapViewModel.CommunityName)
            or nameof(MapViewModel.IsLoading) or nameof(MapViewModel.IsLocating) or nameof(MapViewModel.MapStatus))) return;
        _ = Dispatcher.DispatchAsync(SyncWindowsMapAsync);
    }

    private void OnWindowsMapNavigated(object? sender, WebNavigatedEventArgs args)
    {
        if (args.Result != WebNavigationResult.Success && args.Url?.StartsWith("eshop-map:", StringComparison.Ordinal) != true)
            ShowWindowsFallback();
    }

    private void OnWindowsMapNavigating(object? sender, WebNavigatingEventArgs args)
    {
        if (!Uri.TryCreate(args.Url, UriKind.Absolute, out var command))
        {
            args.Cancel = true;
            return;
        }

        if (Uri.Compare(command, _windowsMapSource!, UriComponents.HttpRequestUrl, UriFormat.UriEscaped,
            StringComparison.Ordinal) == 0) return;

        args.Cancel = true;
        if (command.Scheme != "eshop-map" || !_windowsVisible) return;
        _ = Dispatcher.DispatchAsync(() => HandleWindowsMapCommandAsync(command));
    }

    private async Task HandleWindowsMapCommandAsync(Uri command)
    {
        var values = System.Web.HttpUtility.ParseQueryString(command.Query);
        if (command.Host == "ready")
        {
            _windowsReady = true;
            await SyncWindowsMapAsync();
            if (_windowsReady) _windowsFallback!.IsVisible = false;
            if(!_windowsStartupLocationAttempted&&_viewModel.CurrentLocation is null&&_viewModel.CanUseNativeLocation)
            {
                _windowsStartupLocationAttempted=true;
                await _viewModel.LocateCurrentPositionCommand.ExecuteAsync(null);
            }
            return;
        }
        if (command.Host == "unavailable")
        {
            ShowWindowsFallback();
            return;
        }
        if (!_windowsReady) return;

        switch (command.Host)
        {
            case "search" when (values["q"]??"").Length<=80:
                _viewModel.SearchText=values["q"]??"";
                await _viewModel.SearchNearbyCommand.ExecuteAsync(null);
                break;
            case "scene":
                await _viewModel.SetSceneCommand.ExecuteAsync(values["kind"]??"");
                break;
            case "refresh":
                await _viewModel.RetryCommand.ExecuteAsync(null);
                break;
            case "calendar":
                await SyncWindowsMapAsync();
                break;
            case "community" when Guid.TryParse(values["id"],out var districtId):
                try { await _viewModel.SelectCommunityByIdAsync(districtId); }
                catch(Exception error) when(error is HttpRequestException or OperationCanceledException or InvalidOperationException) { await DisplayAlertAsync("平台小区", "小区暂不可用，请稍后重试。", "确定"); }
                await SyncWindowsMapAsync();break;
            case "pin" when int.TryParse(values["shopId"], out var shopId):
                _viewModel.SelectPin(shopId);
                break;
            case "open" when values["shopId"] == _viewModel.SelectedShop?.Id.ToString(CultureInfo.InvariantCulture):
                await _viewModel.OpenFeaturedCommand.ExecuteAsync(null);
                await SyncWindowsMapAsync();
                break;
            case "enter" when values["shopId"] == _viewModel.SelectedShop?.Id.ToString(CultureInfo.InvariantCulture):
                await _viewModel.OpenSelectedShopCommand.ExecuteAsync(null);break;
            case "contact" when values["shopId"] == _viewModel.SelectedShop?.Id.ToString(CultureInfo.InvariantCulture):
                await OpenContactAsync(values["kind"] ?? "");
                break;
            case "fold":
                _viewModel.ClearShopCommand.Execute(null);
                break;
            case "clear":
                _viewModel.ClearShopCommand.Execute(null);
                break;
            case "locate":
                await _viewModel.LocateCurrentPositionCommand.ExecuteAsync(null);
                break;
            case "location" when double.TryParse(values["lat"], CultureInfo.InvariantCulture, out var deviceLat) &&
                double.TryParse(values["lng"], CultureInfo.InvariantCulture, out var deviceLng) &&
                double.IsFinite(deviceLat) && double.IsFinite(deviceLng) &&
                deviceLat is >= -90 and <= 90 && deviceLng is >= -180 and <= 180:
                var device = CoordinateConverter.Gcj02ToWgs84(deviceLat, deviceLng);
                await _viewModel.ResolveRequestedNativeLocationAsync(new Location(device.Latitude, device.Longitude));
                break;
            case "locationerror":
                var reason=values["reason"]?.Trim();
                if(reason?.Length>160)reason=reason[..160];
                _viewModel.LocationNotice = string.IsNullOrWhiteSpace(reason)
                    ? "暂时无法获取当前位置，请重试定位或移动地图选择区域。"
                    : $"定位失败：{reason}。可重试定位或移动地图选择区域。";
                break;
            case "radius" when int.TryParse(values["meters"], out var radius):
                await _viewModel.SetRadiusCommand.ExecuteAsync(radius);
                break;
            case "more":
                await _viewModel.LoadMoreCommand.ExecuteAsync(null);
                break;
            case "camera" when double.TryParse(values["lat"], CultureInfo.InvariantCulture, out var lat) &&
                double.TryParse(values["lng"], CultureInfo.InvariantCulture, out var lng) &&
                lat is >= -90 and <= 90 && lng is >= -180 and <= 180:
                var center = CoordinateConverter.Gcj02ToWgs84(lat, lng);
                await _viewModel.CameraIdleAsync(center.Latitude, center.Longitude);
                break;
            case "product" when values["shopId"] == _viewModel.SelectedShop?.Id.ToString(CultureInfo.InvariantCulture)
                && int.TryParse(values["productId"], out var productId):
                var row = _viewModel.FeaturedRows.FirstOrDefault(item => item.Product.Id == productId);
                if (row is not null) await _viewModel.OpenFeaturedProductCommand.ExecuteAsync(row);
                break;
        }
    }

    private void ShowWindowsFallback()
    {
        _windowsReady = false;
        if (_windowsFallback is not null) _windowsFallback.IsVisible = true;
        if (_windowsMap is not null) _windowsMap.IsVisible = false;
    }

    private async Task SyncWindowsMapAsync()
    {
        if (!_windowsReady || !_windowsVisible || _windowsMap is null) return;
        var visibleIds=_viewModel.Stores.Select(store=>store.ShopId).ToHashSet();
        var shops = _viewModel.NearbyShops.Where(shop=>visibleIds.Contains(shop.Id)).Select(shop =>
        {
            var location = CoordinateConverter.Wgs84ToGcj02(shop.Latitude, shop.Longitude);
            return new WebMapShop(shop.Id, shop.Name, location.Latitude, location.Longitude,
                shop.DistanceMeters, shop.Rating, shop.IsOpen, shop.CoverImageUrl,
                !string.IsNullOrWhiteSpace(shop.Phone),
                !string.IsNullOrWhiteSpace(shop.WeChatId) || !string.IsNullOrWhiteSpace(shop.WeChatQrUrl),
                HasCoordinates(shop),shop.CategoryName);
        }).ToArray();
        var center = _viewModel.MapCenter is { } point
            ? CoordinateConverter.Wgs84ToGcj02(point.Latitude, point.Longitude)
            : ((double Latitude, double Longitude)?)null;
        var state = new WebMapState(_viewModel.SelectedShop?.Id, _viewModel.FeaturedOpen, _viewModel.FeaturedStatus,
            _viewModel.FeaturedRows.Select(row => new WebMapProduct(row.Product.Id, row.Product.Name,
                _viewModel.SelectedShop is {} selected?new Uri(_windowsMapSource!,
                    $"api/shops/{selected.Id}/local-discovery/image/{row.Product.Id}"+(row.Product.ImageKey is {} key?$"/{key:D}":"")).AbsoluteUri:null,row.Product.ImageKey)).ToArray(),
            center?.Latitude, center?.Longitude, "", _viewModel.MapStatus, _viewModel.HasMore, _viewModel.RadiusMeters, _viewModel.RadiusOptions.ToArray(),_viewModel.SelectedPromotionTags,
            _viewModel.CommunityName=="定位平台小区中"&&!_viewModel.IsLocating?"位置待确认":_viewModel.CommunityName,
            _viewModel.FestivalText,_viewModel.Scene,_viewModel.HasSearchTerm,_viewModel.IsLocating,_viewModel.IsLoading,
            _viewModel.MapCenter?.Latitude,_viewModel.MapCenter?.Longitude,_viewModel.CurrentCommunityId);
        try
        {
            var shopJson = JsonSerializer.Serialize(shops, WebMapJson.Default.WebMapShopArray);
            var stateJson = JsonSerializer.Serialize(state, WebMapJson.Default.WebMapState);
            await _windowsMap.EvaluateJavaScriptAsync($"(window.eshopSetShops({shopJson}),window.eshopSetMapState({stateJson}),true)");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Windows map bridge unavailable: {ex.GetType().Name}");
            ShowWindowsFallback();
        }
    }
}

internal sealed record WebMapShop(int Id, string Name, double Lat, double Lng, int Distance, decimal? Rating,
    bool Open, string? Cover, bool Phone, bool Wechat, bool CanNavigate,string Category);
internal sealed record WebMapProduct(int Id, string Name, string? Picture,Guid? ImageKey=null);
internal sealed record WebMapState(int? ShopId, bool FeaturedOpen, string Status, WebMapProduct[] Products,
    double? Lat, double? Lng, string Quota, string? Error, bool HasMore, int RadiusMeters, int[] RadiusOptions,string PromotionTags,
    string Community,string Festival,string Scene,bool HasSearch,bool Locating,bool Loading,double? CenterLatitude,double? CenterLongitude,Guid? CommunityId);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WebMapShop[]))]
[JsonSerializable(typeof(WebMapState))]
internal partial class WebMapJson : JsonSerializerContext;
#endif
