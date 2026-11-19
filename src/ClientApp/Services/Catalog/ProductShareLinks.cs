using eShop.ClientApp.Models.Catalog;

namespace eShop.ClientApp.Services.Catalog;

public static class ProductShareLinks
{
    public static string Create(string gatewayBase, CatalogItem item)
    {
        if (!Uri.TryCreate(gatewayBase?.TrimEnd('/') + "/", UriKind.Absolute, out var root) ||
            root.Scheme is not ("http" or "https") || root.UserInfo.Length != 0 || root.Query.Length != 0 || root.Fragment.Length != 0)
            throw new InvalidOperationException("请先配置有效的商品服务地址。");
        var route = item.PreviewDay is { } day && item.Id > 0
            ? $"share/preview/{day:yyyy-MM-dd}/products/{item.Id}"
            : item.ShopId > 0
            ? item.Bundle is { } bundle && bundle.Id > 0
                ? $"share/shops/{item.ShopId}/bundles/{bundle.Id}"
                : item.Id > 0 ? $"share/shops/{item.ShopId}/products/{item.Id}" : null
            : item.Id > 0 && item.Bundle is null ? $"share/catalog/products/{item.Id}" : null;
        if (route is null) throw new InvalidOperationException("该商品缺少可分享的商品或店铺标识。");
        return new Uri(root, "platform-admin-api/" + route).AbsoluteUri;
    }
}
