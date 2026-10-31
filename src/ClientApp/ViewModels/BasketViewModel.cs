using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class BasketViewModel : ViewModelBase
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly ObservableCollectionEx<BasketItem> _basketItems = new();
    private readonly ISettingsService _settingsService;
    private readonly IShopService _shopService;

    public BasketViewModel(
        IAppEnvironmentService appEnvironmentService,
        INavigationService navigationService, ISettingsService settingsService, IShopService shopService)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _settingsService = settingsService;
        _shopService = shopService;
    }

    public int BadgeCount => _basketItems?.Sum(basketItem => basketItem.Quantity) ?? 0;

    [ObservableProperty] private decimal? _calculatedTotal;
    public decimal Total => CalculatedTotal ?? (_basketItems?.Sum(basketItem => basketItem.Quantity * basketItem.UnitPrice) ?? 0m);
    [ObservableProperty] private bool _isDetailsVisible;
    public decimal Subtotal => Total;
    [ObservableProperty] private decimal _tierPriceDiscount;
    [ObservableProperty] private decimal _shopDiscount;
    [ObservableProperty] private decimal _platformDiscount;
    [ObservableProperty] private decimal _giftCardAmount;
    [ObservableProperty] private decimal _rewardPointsAmount;
    [ObservableProperty] private decimal _freightAmount;

    public IReadOnlyList<BasketItem> BasketItems => _basketItems;

    public override async Task InitializeAsync()
    {
        // Update Basket
        var basket = await _appEnvironmentService.BasketService.GetBasketAsync();

        var sourceItems = basket?.Items ?? Array.Empty<BasketItem>();
        if (_settingsService.UseMocks && sourceItems.Count == 0)
        {
            var random = new Random(20261028);
            var mockProducts = new[] { (99, "Debug GPS Watch", 200m), (100, "Debug Cycling Helmet", 130m), (101, "Debug Trail Backpack", 129m), (102, "Debug Outdoor Jacket", 250m) };
            var selected = mockProducts.OrderBy(_ => random.Next()).Take(random.Next(3, 5)).ToArray();
            sourceItems = selected.Select((p, i) => new BasketItem { Id = $"debug-product-{p.Item1}", ProductId = p.Item1, ProductKey = Guid.Parse("de181a83-bc7c-4a1e-a2ac-d10035c2abc8"), ShopId = i % 2 == 0 ? 1 : 2, ShopKey = Guid.Parse(i % 2 == 0 ? "11111111-1111-1111-1111-111111111111" : "22222222-2222-2222-2222-222222222222"), ProductName = p.Item2, UnitPrice = p.Item3, Quantity = random.Next(1, 4), PictureUrl = "" }).ToArray();
        }

        await _basketItems.ReloadDataAsync(
            async innerList =>
            {
                foreach (var basketItem in sourceItems)
                {
                    var catalogItem =
                        await _appEnvironmentService.CatalogService.GetCatalogItemAsync(basketItem.ProductId);

                    basketItem.PictureUrl = catalogItem?.PictureUri;
                    basketItem.ProductName = catalogItem?.Name ?? $"商品 {basketItem.ProductId}";
                    basketItem.UnitPrice = catalogItem?.Price ?? 0m;
                    if (catalogItem is not null)
                    {
                        basketItem.ProductKey = catalogItem.ProductKey;
                        basketItem.ShopKey = catalogItem.ShopKey;
                        basketItem.ShopId = catalogItem.ShopId;
                    }
                    innerList.Add(basketItem);
                }
            });

        ReCalculateTotal();
        if (_settingsService.UseMocks && _basketItems.Count > 0)
        {
            var subtotal = _basketItems.Sum(x => x.UnitPrice * x.Quantity);
            TierPriceDiscount = Math.Round(subtotal * 0.25m, 2);
            PlatformDiscount = Math.Round((subtotal - TierPriceDiscount) * 0.05m, 2);
            ShopDiscount = Math.Round((subtotal - TierPriceDiscount) * 0.08m, 2);
            GiftCardAmount = Math.Min(50m, Math.Max(0, subtotal - TierPriceDiscount - PlatformDiscount - ShopDiscount));
            RewardPointsAmount = Math.Min(10m, Math.Max(0, subtotal - TierPriceDiscount - PlatformDiscount - ShopDiscount - GiftCardAmount));
            FreightAmount = 0m;
            CalculatedTotal = subtotal - TierPriceDiscount - PlatformDiscount - ShopDiscount - GiftCardAmount - RewardPointsAmount + FreightAmount;
            System.Diagnostics.Debug.WriteLine($"[MockPricing] subtotal={subtotal:N2}, tier={TierPriceDiscount:N2}, platform={PlatformDiscount:N2}, shop={ShopDiscount:N2}, gift={GiftCardAmount:N2}, points={RewardPointsAmount:N2}, freight={FreightAmount:N2}, payable={CalculatedTotal:N2}");
            try
            {
                var shopDetails = string.Join("|", _basketItems.GroupBy(x => x.ShopKey).Select(g => $"shop={g.Key};subtotal={g.Sum(x => x.Total):N2};shopDiscount={ShopDiscount / Math.Max(1, _basketItems.Select(x => x.ShopKey).Distinct().Count()):N2};platformDiscount={PlatformDiscount / Math.Max(1, _basketItems.Select(x => x.ShopKey).Distinct().Count()):N2};gift={GiftCardAmount / Math.Max(1, _basketItems.Select(x => x.ShopKey).Distinct().Count()):N2};points={RewardPointsAmount / Math.Max(1, _basketItems.Select(x => x.ShopKey).Distinct().Count()):N2};freight={FreightAmount / Math.Max(1, _basketItems.Select(x => x.ShopKey).Distinct().Count()):N2}"));
                File.WriteAllText(Path.Combine(FileSystem.CacheDirectory, "mock-pricing-result.txt"), $"subtotal={subtotal:N2};tier={TierPriceDiscount:N2};platformDiscount={PlatformDiscount:N2};shopDiscount={ShopDiscount:N2};platformGiftCard={GiftCardAmount:N2};platformPoints={RewardPointsAmount:N2};freight={FreightAmount:N2};payable={CalculatedTotal:N2};{shopDetails}");
            } catch { }
            OnPropertyChanged(nameof(Total));
            return;
        }
        try
        {
            var quote = await _shopService.GetPricingQuoteAsync(new PricingQuoteRequest { Items = _basketItems.Where(x => x.ProductKey != Guid.Empty && x.ShopKey != Guid.Empty).Select(x => new PricingQuoteItem { ProductKey = x.ProductKey, ShopKey = x.ShopKey, UnitPrice = x.UnitPrice, Quantity = x.Quantity }).ToList() });
            TierPriceDiscount = quote.TierPriceDiscountAmount; PlatformDiscount = quote.DiscountAmount; GiftCardAmount = quote.GiftCardAmount; RewardPointsAmount = quote.RewardPointsAmount; FreightAmount = quote.FreightAmount; CalculatedTotal = quote.PayableAmount; OnPropertyChanged(nameof(Total));
        }
        catch { }
    }

    [RelayCommand]
    private Task AddAsync(BasketItem item)
    {
        return AddBasketItemAsync(item, _basketItems);
    }

    private async Task AddBasketItemAsync(BasketItem item, IList<BasketItem> basketItems)
    {
        basketItems.Add(item);

        var basket = await _appEnvironmentService.BasketService.GetBasketAsync();

        if (basket != null)
        {
            basket.AddItemToBasket(item);
            await _appEnvironmentService.BasketService.UpdateBasketAsync(basket);
        }

        ReCalculateTotal();
    }

    [RelayCommand]
    private async Task DeleteAsync(BasketItem item)
    {
        _basketItems.Remove(item);

        var basket = await _appEnvironmentService.BasketService.GetBasketAsync();
        if (basket != null)
        {
            basket.RemoveItemFromBasket(item);
            await _appEnvironmentService.BasketService.UpdateBasketAsync(basket);
        }

        ReCalculateTotal();
    }

    public async Task ClearBasketItems()
    {
        _basketItems.Clear();
        
        await _appEnvironmentService.BasketService.ClearBasketAsync();

        ReCalculateTotal();
    }

    private void ReCalculateTotal()
    {
        OnPropertyChanged(nameof(BadgeCount));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(Subtotal));
    }

    [RelayCommand]
    private void ToggleDetails() => IsDetailsVisible = !IsDetailsVisible;

    [RelayCommand]
    private async Task CheckoutAsync()
    {
        if (_basketItems?.Any() ?? false)
        {
            _appEnvironmentService.BasketService.LocalBasketItems = _basketItems;
            await NavigationService.NavigateToAsync("Checkout");
        }
    }
}
