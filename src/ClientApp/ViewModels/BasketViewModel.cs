using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Services.Identity;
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
    private readonly IShopContext _shopContext;
    private readonly IStoreCommerceService _storeCommerce;
    private int? _requestedShopId;
    private int _loadVersion;
    private readonly CustomerContext _customers;
    private readonly Dictionary<BasketItem, eShop.StoreCommerce.StoreCartLine> _storeLines = new();
    private long _storeRevision;

    public BasketViewModel(
        IAppEnvironmentService appEnvironmentService,
        INavigationService navigationService, ISettingsService settingsService, IShopService shopService,
        IShopContext shopContext = null, IStoreCommerceService storeCommerce = null, CustomerContext customers = null)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _settingsService = settingsService;
        _shopService = shopService;
        _shopContext = shopContext;
        _storeCommerce = storeCommerce;
        _customers = customers;
        if (_shopContext is not null) _shopContext.ShopChanged += OnShopChanged;
    }

    public string BasketTitle => _shopContext?.CurrentShop is { } shop ? $"{shop.Name} · 购物车" : "购物车";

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

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
        => _requestedShopId = ShopContext.ReadShopId(query);

    private void OnShopChanged(object sender, EventArgs args)
    {
        Interlocked.Increment(ref _loadVersion);
        if (Application.Current?.Dispatcher is { IsDispatchRequired: true } dispatcher)
            dispatcher.Dispatch(async () => await RefreshShopCartAsync());
        else
            _ = RefreshShopCartAsync();
    }

    private async Task RefreshShopCartAsync()
    {
        OnPropertyChanged(nameof(BasketTitle));
        _basketItems.Clear();
        _storeLines.Clear();
        ResetTotals();
        try { await InitializeAsync(); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    public override async Task InitializeAsync()
    {
        if (_requestedShopId is int requestedShop && _shopContext is not null)
        {
            _requestedShopId = null;
            await _shopContext.SetShopAsync(requestedShop);
        }
        var version = Interlocked.Increment(ref _loadVersion);
        var customer = _customers?.Current.Scope;
        if (_shopContext?.CurrentShopId is int shopId)
        {
            var cart = await _storeCommerce.GetStoreCartAsync(shopId, CancellationToken.None);
            if (version == _loadVersion && (customer is null || _customers.IsCurrent(customer)) && _shopContext.CurrentShopId == shopId) ShowStoreCart(shopId, cart);
            return;
        }
        // Update Basket
        var basket = await _appEnvironmentService.BasketService.GetBasketAsync();

        if (version != _loadVersion || (customer is not null && !_customers.IsCurrent(customer))) return;
        var sourceItems = basket?.Items ?? Array.Empty<BasketItem>();
        if (_settingsService.UseMocks && sourceItems.Count == 0)
        {
            var random = new Random(20261028);
            var mockProducts = new[] { (99, "Debug GPS Watch", 200m), (100, "Debug Cycling Helmet", 130m), (101, "Debug Trail Backpack", 129m), (102, "Debug Outdoor Jacket", 250m) };
            var selected = mockProducts.OrderBy(_ => random.Next()).Take(random.Next(3, 5)).ToArray();
            sourceItems = selected.Select((p, i) => new BasketItem { Id = $"debug-product-{p.Item1}", ProductId = p.Item1, ProductKey = Guid.Parse("de181a83-bc7c-4a1e-a2ac-d10035c2abc8"), ShopId = i % 2 == 0 ? 1 : 2, ShopKey = Guid.Parse(i % 2 == 0 ? "11111111-1111-1111-1111-111111111111" : "22222222-2222-2222-2222-222222222222"), ProductName = p.Item2, UnitPrice = p.Item3, Quantity = random.Next(1, 4), PictureUrl = "" }).ToArray();
        }

        var loadedItems = new List<BasketItem>();
        foreach (var basketItem in sourceItems)
        {
            var catalogItem =
                await _appEnvironmentService.CatalogService.GetCatalogItemAsync(basketItem.ProductId);
            if (version != _loadVersion || (customer is not null && !_customers.IsCurrent(customer))) return;

            basketItem.PictureUrl = catalogItem?.PictureUri;
            basketItem.ProductName = catalogItem?.Name ?? $"商品 {basketItem.ProductId}";
            basketItem.UnitPrice = catalogItem?.Price ?? 0m;
            if (catalogItem is not null)
            {
                basketItem.ProductKey = catalogItem.ProductKey;
                basketItem.ShopKey = catalogItem.ShopKey;
                basketItem.ShopId = catalogItem.ShopId;
            }
            loadedItems.Add(basketItem);
        }
        _basketItems.ReloadData(loadedItems);

        if (version != _loadVersion || (customer is not null && !_customers.IsCurrent(customer))) return;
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
            if (version != _loadVersion || (customer is not null && !_customers.IsCurrent(customer))) return;
            TierPriceDiscount = quote.TierPriceDiscountAmount; PlatformDiscount = quote.DiscountAmount; GiftCardAmount = quote.GiftCardAmount; RewardPointsAmount = quote.RewardPointsAmount; FreightAmount = quote.FreightAmount; CalculatedTotal = quote.PayableAmount; OnPropertyChanged(nameof(Total));
        }
        catch { }
    }

    private void ResetTotals()
    {
        TierPriceDiscount = ShopDiscount = PlatformDiscount = GiftCardAmount = RewardPointsAmount = FreightAmount = 0m;
        CalculatedTotal = null;
        ReCalculateTotal();
    }

    private void ShowStoreCart(int shopId, eShop.StoreCommerce.StoreCart cart)
    {
        if (_customers is not null)
            _customers.TrySetBasketCount(_customers.Current.Scope, shopId, cart.Items.Sum(line => line.Quantity));
        _storeRevision = cart.Revision;
        _storeLines.Clear();
        foreach (var line in cart.Items)
        {
            var item = new BasketItem { ShopId = shopId, ProductId = line.ProductId, ProductKey = line.ProductKey,
                ProductName = line.Name, Quantity = line.Quantity, UnitPrice = line.UnitPrice };
            _storeLines.Add(item, line);
        }
        _basketItems.ReloadData(_storeLines.Keys);
        ResetTotals();
        ShopDiscount = cart.CouponDiscount;
        CalculatedTotal = cart.Total;
        ReCalculateTotal();
    }

    [RelayCommand]
    private Task AddAsync(BasketItem item)
    {
        return item is null || _shopContext?.CurrentShopId is not null
            ? Task.CompletedTask : AddBasketItemAsync(item, _basketItems);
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
        if (_shopContext?.CurrentShopId is int shopId)
        {
            if (!_storeLines.TryGetValue(item, out var line)) return;
            var version = _loadVersion;
            var customer = _customers?.Current.Scope;
            var request = new eShop.StoreCommerce.StoreCartChange(line.ProductId, 0, _storeRevision)
            { BundleId = line.BundleId, AttributeValueIds = line.AttributeValueIds };
            var cart = await _storeCommerce.ChangeStoreCartAsync(shopId, request, CancellationToken.None);
            if (version == _loadVersion && (customer is null || _customers.IsCurrent(customer)) && _shopContext.CurrentShopId == shopId) ShowStoreCart(shopId, cart);
            return;
        }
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
        if (_shopContext?.CurrentShopId is not null) return;
        await _appEnvironmentService.BasketService.ClearBasketAsync();
        _basketItems.Clear();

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
        if (_shopContext?.CurrentShopId is not null)
        {
            await StoreOrdersAsync();
            return;
        }
        if (_basketItems?.Any() ?? false)
        {
            _appEnvironmentService.BasketService.LocalBasketItems = _basketItems;
            await NavigationService.NavigateToAsync("Checkout");
        }
    }
    [RelayCommand]
    private Task StoreOrdersAsync() => NavigationService.NavigateToAsync("StoreCheckout",
        _shopContext?.CurrentShopId is int shopId ? new Dictionary<string, object> { ["shopId"] = shopId } : null);
}
