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

    private View CreateWindowsMap(string url)
    {
        var root = new Grid();
        _windowsFallback = CreateWindowsContent();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var source) || source.Scheme is not ("http" or "https"))
        {
            root.Add(_windowsFallback);
            return root;
        }

        _windowsMapSource = source;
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
            or nameof(MapViewModel.HasMore) or nameof(MapViewModel.RadiusMeters))) return;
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
            case "pin" when int.TryParse(values["shopId"], out var shopId):
                _viewModel.SelectPin(shopId);
                break;
            case "open" when values["shopId"] == _viewModel.SelectedShop?.Id.ToString(CultureInfo.InvariantCulture):
                await _viewModel.OpenFeaturedCommand.ExecuteAsync(null);
                await SyncWindowsMapAsync();
                break;
            case "contact" when values["shopId"] == _viewModel.SelectedShop?.Id.ToString(CultureInfo.InvariantCulture):
                await OpenContactAsync(values["kind"] ?? "");
                break;
            case "fold":
                _viewModel.CloseFeaturedCommand.Execute(null);
                break;
            case "clear":
                _viewModel.ClearShopCommand.Execute(null);
                break;
            case "locate":
                await _viewModel.LocateCurrentPositionCommand.ExecuteAsync(null);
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
        var shops = _viewModel.NearbyShops.Select(shop =>
        {
            var location = CoordinateConverter.Wgs84ToGcj02(shop.Latitude, shop.Longitude);
            return new WebMapShop(shop.Id, shop.Name, location.Latitude, location.Longitude,
                shop.DistanceMeters, shop.Rating, shop.IsOpen, shop.CoverImageUrl,
                !string.IsNullOrWhiteSpace(shop.Phone),
                !string.IsNullOrWhiteSpace(shop.WeChatId) || !string.IsNullOrWhiteSpace(shop.WeChatQrUrl),
                HasCoordinates(shop));
        }).ToArray();
        var center = _viewModel.MapCenter is { } point
            ? CoordinateConverter.Wgs84ToGcj02(point.Latitude, point.Longitude)
            : ((double Latitude, double Longitude)?)null;
        var state = new WebMapState(_viewModel.SelectedShop?.Id, _viewModel.FeaturedOpen, _viewModel.FeaturedStatus,
            _viewModel.FeaturedRows.Select(row => new WebMapProduct(row.Product.Id, row.Product.Name,
                row.PhotoBytes is { Length: > 0 } bytes ? $"data:image/webp;base64,{Convert.ToBase64String(bytes)}" : null)).ToArray(),
            center?.Latitude, center?.Longitude, _viewModel.QuotaHint, _viewModel.MapNotice, _viewModel.HasMore, _viewModel.RadiusMeters, _viewModel.RadiusOptions.ToArray());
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
    bool Open, string? Cover, bool Phone, bool Wechat, bool CanNavigate);
internal sealed record WebMapProduct(int Id, string Name, string? Picture);
internal sealed record WebMapState(int? ShopId, bool FeaturedOpen, string Status, WebMapProduct[] Products,
    double? Lat, double? Lng, string Quota, string? Error, bool HasMore, int RadiusMeters, int[] RadiusOptions);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WebMapShop[]))]
[JsonSerializable(typeof(WebMapState))]
internal partial class WebMapJson : JsonSerializerContext;
#endif
