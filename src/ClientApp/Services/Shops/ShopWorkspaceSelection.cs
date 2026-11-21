#nullable enable
namespace eShop.ClientApp.Services.Shops;

// Customer browsing stays multi-shop. An entered operational workspace stays on its own shop.
internal sealed record ShopWorkspaceSelection(ShopDirectoryEntry? Selected, bool Locked, string Message)
{
    internal static ShopWorkspaceSelection Resolve(IReadOnlyList<ShopDirectoryEntry> shops,
        int? requested = null, int? current = null, int? previous = null)
    {
        var owned = shops.Where(shop => shop.Role == "Owner").ToArray();
        if (owned.Length > 1) return new(null,true,"店主归属存在多店旧数据，请平台核对，暂不能选择操作。" );
        if ((requested ?? current) is { } id)
        {
            var selected = shops.FirstOrDefault(shop => shop.Id == id);
            return new(selected,true,selected is null ? "当前店铺不可访问或没有经营权限，请返回店铺入口。" : "");
        }
        if (owned.Length == 1) return new(owned[0],true,"");
        if (shops.Count == 1) return new(shops[0],true,"");
        return new(shops.FirstOrDefault(shop=>shop.Id==previous),false,
            shops.Count==0 ? "当前账号没有可经营的店铺。" : "请先从店铺入口进入要经营的店铺。" );
    }
}
