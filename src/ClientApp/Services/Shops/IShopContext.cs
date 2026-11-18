#nullable enable
using System.Globalization;

namespace eShop.ClientApp.Services.Shops;

public interface IShopContext
{
    int? CurrentShopId { get; }
    ShopDirectoryEntry? CurrentShop { get; }
    event EventHandler? ShopChanged;
    Task SetShopAsync(int shopId);
    void ClearShop();
}

public sealed class ShopContext : IShopContext
{
    private readonly IShopWorkspaceService _directory;
    private readonly eShop.ClientApp.Services.Identity.CustomerContext? _customers;
    private long _selection;
    private ShopDirectoryEntry? _currentShop;

    public ShopContext(IShopWorkspaceService directory,
        eShop.ClientApp.Services.Identity.CustomerContext? customers = null)
    {
        _directory = directory;
        _customers = customers;
        if (customers is not null) customers.Changed += OnCustomerChanged;
    }

    public ShopDirectoryEntry? CurrentShop => _customers is null ? _currentShop : _customers.CurrentShop;
    public int? CurrentShopId => CurrentShop?.Id;
    public event EventHandler? ShopChanged;

    private void OnCustomerChanged()
    {
        var shop = _customers!.CurrentShop;
        if (ReferenceEquals(shop, _currentShop)) return;
        _currentShop = shop;
        Interlocked.Increment(ref _selection);
        ShopChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetShopAsync(int shopId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(shopId);
        var selection = Interlocked.Increment(ref _selection);
        var scope = _customers?.Current.Scope;
        if (shopId == CurrentShopId) return;

        ShopDirectoryEntry? shop;
        if (scope is { IsAuthenticated: false } && _customers?.Nearby?.Shops.FirstOrDefault(item => item.Id == shopId) is { } nearby)
            shop = new ShopDirectoryEntry(nearby.Id, nearby.Name, nearby.CategoryName, nearby.Address, false,
                nearby.Latitude, nearby.Longitude, nearby.Rating, nearby.IsOpen,
                nearby.DeliveryRadiusMeters, nearby.SupportsPickup, nearby.CoverImageUrl);
        else
            shop = await _directory.GetStoreDirectoryEntryAsync(shopId, CancellationToken.None);
        if (selection != Interlocked.Read(ref _selection)) return;
        if (scope is not null && !_customers!.IsCurrent(scope)) return;
        if (shop is null) throw new InvalidOperationException("本店当前不可访问。");

        if (scope is not null)
            _customers!.TrySetShop(scope, shop);
        else
        {
            _currentShop = shop;
            ShopChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ClearShop()
    {
        Interlocked.Increment(ref _selection);
        if (_customers is not null)
        {
            _customers.TrySetShop(_customers.Current.Scope, null);
            return;
        }
        if (_currentShop is null) return;
        _currentShop = null;
        ShopChanged?.Invoke(this, EventArgs.Empty);
    }
    internal static int? ReadShopId(IDictionary<string, object> query)
    {
        if (!query.TryGetValue("shopId", out var value)) return null;
        if (int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None,
                CultureInfo.InvariantCulture, out var id) && id > 0)
            return id;
        throw new ArgumentException("shopId 必须是正整数。", nameof(query));
    }
}
