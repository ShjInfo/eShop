#nullable enable
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class MapViewModel
{
    private CancellationTokenSource? _featuredCts;
    private Location? _selectedCameraCenter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeaturedProducts))]
    private IReadOnlyList<FeaturedProductRow> _featuredRows = [];
    [ObservableProperty] private bool _featuredOpen;
    [ObservableProperty] private string _featuredStatus = "";

    public bool HasFeaturedProducts => FeaturedRows.Count != 0;
    public bool HasSelectedShop => SelectedShop is not null;
    public string SelectedRating => SelectedShop?.Rating is { } rating ? $"评分 {rating:0.##}" : "暂无评分";
    public string SelectedBusinessHours => SelectedShop?.IsOpen == true ? "营业中" : "已打烊";

    partial void OnSelectedShopChanged(NearbyShop? value)
    {
        CloseFeatured();
        if (value is not null) _ = SelectCurrentShopAsync(value);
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

    private async Task SelectCurrentShopAsync(NearbyShop shop)
    {
        try
        {
            if (_shops is not null) await _shops.SetShopAsync(shop.Id);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException)
        {
            if (SelectedShop?.Id == shop.Id) FeaturedStatus = "暂时无法打开店铺，请重试。";
        }
    }

    [RelayCommand]
    private void ClearShop()
    {
        SelectedShop = null;
    }

    [RelayCommand]
    private Task OpenSelectedShopAsync() => SelectedShop is { } shop
        ? NavigationService.NavigateToAsync("//Main/Catalog", new Dictionary<string, object> { ["shopId"] = shop.Id })
        : Task.CompletedTask;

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
        FeaturedStatus = "正在加载推荐商品…";
        FeaturedOpen = true;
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
            if (!cts.IsCancellationRequested) FeaturedStatus = "推荐商品暂不可用。";
        }
        finally { if (ReferenceEquals(_featuredCts, cts)) _featuredCts = null; }
    }

    private async Task LoadPhotoAsync(int shopId, FeaturedProductRow row, CancellationToken ct)
    {
        try
        {
            var bytes = await _featured!.GetFeaturedPhotoAsync(shopId, row.Product, ct);
            if (!ct.IsCancellationRequested && bytes is { Length: > 0 })
            {
                row.PhotoBytes = bytes;
                row.Picture = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException)
        {
            // A single unavailable image must not hide its product or the shop card.
        }
    }

    [RelayCommand]
    private Task OpenFeaturedProductAsync(FeaturedProductRow? row)
    {
        if (SelectedShop is not { } shop || !FeaturedOpen || row is null || !FeaturedRows.Contains(row))
            return Task.CompletedTask;

        return NavigationService.NavigateToAsync("//Main/Catalog", new Dictionary<string, object>
        {
            ["shopId"] = shop.Id,
            ["productId"] = row.Product.Id
        });
    }
}

public partial class FeaturedProductRow(FeaturedProduct product) : ObservableObject
{
    public FeaturedProduct Product { get; } = product;
    internal byte[]? PhotoBytes { get; set; }
    [ObservableProperty] private ImageSource? _picture;
}
