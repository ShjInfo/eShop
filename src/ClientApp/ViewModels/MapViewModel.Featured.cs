#nullable enable
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class MapViewModel
{
    private CancellationTokenSource? _featuredCts;
    private Location? _selectedCameraCenter;

    [ObservableProperty] private IReadOnlyList<FeaturedProductRow> _featuredRows = [];
    [ObservableProperty] private bool _featuredOpen;
    [ObservableProperty] private string _featuredStatus = "";

    public bool HasSelectedShop => SelectedShop is not null;
    public string SelectedRating => SelectedShop?.Rating is { } rating ? $"评分 {rating:0.##}" : "暂无评分";
    public string SelectedBusinessHours => SelectedShop?.IsOpen == true ? "营业中" : "已打烊";

    partial void OnSelectedShopChanged(NearbyShop? value)
    {
        CloseFeatured();
        OnPropertyChanged(nameof(HasSelectedShop));
        OnPropertyChanged(nameof(SelectedRating));
        OnPropertyChanged(nameof(SelectedBusinessHours));
    }

    public Location? SelectPin(int shopId)
    {
        var shop = NearbyShops.FirstOrDefault(item => item.Id == shopId);
        if (shop is null) return null;
        _idleCts?.Cancel();
        SelectedShop = shop;
        _selectedCameraCenter = new Location(shop.Latitude, shop.Longitude);
        return _selectedCameraCenter;
    }

    [RelayCommand]
    private void ClearShop()
    {
        SelectedShop = null;
    }

    [RelayCommand]
    private void CloseFeatured()
    {
        _featuredCts?.Cancel();
        FeaturedOpen = false;
        FeaturedRows = [];
        FeaturedStatus = "";
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenFeaturedAsync()
    {
        if (!_visible || FeaturedOpen || SelectedShop is not { } shop) return;
        FeaturedOpen = true;
        FeaturedStatus = "正在加载推荐商品…";
        using var cts = new CancellationTokenSource();
        _featuredCts = cts;
        try
        {
            var products = _featured is null ? [] : await _featured.GetFeaturedAsync(shop.Id, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            var rows = products.Take(6).Select(product => new FeaturedProductRow(product)).ToArray();
            FeaturedRows = rows;
            FeaturedStatus = rows.Length == 0 ? "暂无推荐。" : "";
            if (_featured is not null)
                await Task.WhenAll(rows.Select(row => LoadPhotoAsync(shop.Id, row, cts.Token)));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!cts.IsCancellationRequested) FeaturedStatus = "暂无推荐。";
        }
        finally { if (ReferenceEquals(_featuredCts, cts)) _featuredCts = null; }
    }

    private async Task LoadPhotoAsync(int shopId, FeaturedProductRow row, CancellationToken ct)
    {
        try
        {
            var bytes = await _featured!.GetFeaturedPhotoAsync(shopId, row.Product, ct);
            if (!ct.IsCancellationRequested && bytes is { Length: > 0 })
                row.Picture = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException)
        {
            // A single unavailable image must not hide its product or the shop card.
        }
    }

    [RelayCommand]
    private Task OpenShopAsync() => NavigateToShopAsync(null);

    [RelayCommand]
    private Task OpenFeaturedProductAsync(FeaturedProductRow? row) =>
        row is not null && FeaturedRows.Contains(row) ? NavigateToShopAsync(row.Product.Id) : Task.CompletedTask;

    private Task NavigateToShopAsync(int? productId)
    {
        if (SelectedShop is not { } shop) return Task.CompletedTask;
        var query = new Dictionary<string, object> { ["shopId"] = shop.Id };
        if (productId.HasValue) query["productId"] = productId.Value;
        // This customer-browse route already consumes both keys. B6b owns the future storefront route.
        return NavigationService.NavigateToAsync("ShopWorkspace", query);
    }
}

public partial class FeaturedProductRow(FeaturedProduct product) : ObservableObject
{
    public FeaturedProduct Product { get; } = product;
    public string PriceLabel => $"{Product.Price:0.##} {Product.Currency}";
    [ObservableProperty] private ImageSource? _picture;
}
