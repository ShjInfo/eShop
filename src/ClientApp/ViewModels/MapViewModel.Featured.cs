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

    [ObservableProperty] private string _selectedPromotionTags="特色";
    [ObservableProperty] private FeaturedProductRow? _currentFeatured;
    public bool HasFeaturedProducts => FeaturedRows.Count != 0;
    public bool HasSelectedShop => SelectedShop is not null;
    public string SelectedRating => SelectedShop?.Rating is { } rating ? $"评分 {rating:0.##}" : "暂无评分";
    public string SelectedBusinessHours => SelectedShop?.IsOpen == true ? "营业中"
        : SelectedShop?.BusinessHoursMessage ?? "本店休息中，仍可下单，营业后处理。";

    partial void OnSelectedShopChanged(NearbyShop? value)
    {
        CloseFeatured();
        if (value is not null) _ = OpenFeaturedAsync();
        OnPropertyChanged(nameof(HasSelectedShop));
        OnPropertyChanged(nameof(SelectedRating));
        OnPropertyChanged(nameof(SelectedBusinessHours));
    }

    public async Task<string> DirectoryIntroductionAsync(NearbyShop shop){try{return await (_discovery?.GetMapIntroductionAsync(shop.Id,CancellationToken.None)??Task.FromResult<string?>(null))??shop.CategoryName;}catch(Exception e)when(e is HttpRequestException or InvalidOperationException or OperationCanceledException){return shop.CategoryName;}}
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
    private Task OpenSelectedShopAsync()
    {
        if(SelectedShop is not {} shop)return Task.CompletedTask;
        var product=CurrentFeatured is {} selected&&FeaturedRows.Contains(selected)?selected.Product:null;
#if ANDROID && DEBUG
        Android.Util.Log.Info("eShop.ShopEntry",$"Enter shop={shop.Id} product={product?.Id} name={product?.Name}");
#endif
        var query=new Dictionary<string,object>{["shopId"]=shop.Id,["browseShop"]=true};
        if(product is not null)query["productId"]=product.Id;
        return NavigationService.NavigateToAsync("//Main/Catalog",query);
    }

    [RelayCommand]
    private void CloseFeatured()
    {
        _featuredCts?.Cancel();
        FeaturedOpen = false;
        FeaturedRows = [];CurrentFeatured=null;SelectedPromotionTags="特色";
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
            if(_discovery is not null){
                try{var facts=await _discovery.GetMapDiscoveryAsync(shop.Id,cts.Token);cts.Token.ThrowIfCancellationRequested();var tags=new List<string>();if(facts.Items.Any(p=>p.DailyDeal))tags.Add("优惠");if(facts.Items.Any(p=>p.Lottery))tags.Add("抽奖");tags.Add("特色");SelectedPromotionTags=string.Join(" · ",tags);}
                catch(Exception e)when(e is HttpRequestException or InvalidOperationException){ }
            }
            var products = _featured is null ? [] : await _featured.GetFeaturedAsync(shop.Id, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            var rows = products.Take(6).Select(product => new FeaturedProductRow(product)).ToArray();
            FeaturedRows = rows;CurrentFeatured=rows.FirstOrDefault();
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
            ["productId"] = row.Product.Id,
            ["browseShop"] = true
        });
    }
}

public partial class FeaturedProductRow(FeaturedProduct product) : ObservableObject
{
    public FeaturedProduct Product { get; } = product;
    internal byte[]? PhotoBytes { get; set; }
    [ObservableProperty] private ImageSource? _picture;
}
