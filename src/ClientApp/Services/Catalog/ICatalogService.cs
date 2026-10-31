#nullable enable
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Images;

namespace eShop.ClientApp.Services.Catalog;

public interface ICatalogService
{
    Task<IEnumerable<CatalogBrand>> GetCatalogBrandAsync();
    Task<IEnumerable<CatalogItem>> FilterAsync(int catalogBrandId, int catalogTypeId);
    Task<IEnumerable<CatalogType>> GetCatalogTypeAsync();
    Task<IEnumerable<CatalogItem>> GetCatalogAsync(bool includeUnpublished = false);
    Task<CatalogRoot> GetCatalogPageAsync(string? search, string? searchField, int? brandId, int? typeId, int pageIndex, int pageSize, bool includeUnpublished = false);

    Task<CatalogItem> GetCatalogItemAsync(int catalogItemId);
    Task<CatalogItem> CreateCatalogItemAsync(CatalogItem item);
    Task<CatalogItem> UpdateCatalogItemAsync(CatalogItem item);
    Task DeleteCatalogItemAsync(int id);
    Task<CatalogItem> UploadProductImageAsync(int id, PreparedImage image);
}
