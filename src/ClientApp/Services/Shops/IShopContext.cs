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

public sealed class ShopContext(IShopWorkspaceService directory) : IShopContext
{
    private long _selection;
    public ShopDirectoryEntry? CurrentShop { get; private set; }
    public int? CurrentShopId => CurrentShop?.Id;
    public event EventHandler? ShopChanged;

    public async Task SetShopAsync(int shopId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(shopId);
        var selection = Interlocked.Increment(ref _selection);
        if (shopId == CurrentShopId) return;

        var shops = await directory.GetStoreDirectoryAsync(false, CancellationToken.None);
        if (selection != Interlocked.Read(ref _selection)) return;
        var shop = shops.FirstOrDefault(entry => entry.Id == shopId)
            ?? throw new InvalidOperationException("本店当前不可访问。");
        CurrentShop = shop;
        ShopChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearShop()
    {
        Interlocked.Increment(ref _selection);
        if (CurrentShop is null) return;
        CurrentShop = null;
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
