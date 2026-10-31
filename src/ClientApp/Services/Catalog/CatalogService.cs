#nullable enable
using eShop.ClientApp.Helpers;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.FixUri;
using eShop.ClientApp.Services.Images;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.RequestProvider;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.Catalog;

public class CatalogService : ICatalogService
{
    private const string ApiUrlBase = "api/catalog";
    private const string ApiVersion = "api-version=2.0";

    private readonly IFixUriService _fixUriService;
    private readonly IRequestProvider _requestProvider;
    private readonly ISettingsService _settingsService;
    private readonly IIdentityService _identityService;

    public CatalogService(ISettingsService settingsService, IRequestProvider requestProvider,
        IFixUriService fixUriService, IIdentityService identityService)
    {
        _settingsService = settingsService;
        _requestProvider = requestProvider;
        _fixUriService = fixUriService;
        _identityService = identityService;
    }

    public async Task<IEnumerable<CatalogItem>> FilterAsync(int catalogBrandId, int catalogTypeId)
    {
        var uri = UriHelper.CombineUri(_settingsService.GatewayCatalogEndpointBase,
            $"{ApiUrlBase}/items?type={catalogTypeId}&brand={catalogBrandId}&PageSize=100&PageIndex=0&{ApiVersion}");

        var catalog = await _requestProvider.GetAsync<CatalogRoot>(uri).ConfigureAwait(false);

        if (catalog?.Data is null)
        {
            return Enumerable.Empty<CatalogItem>();
        }

        _fixUriService.FixCatalogItemPictureUri(catalog.Data);
        return catalog.Data;
    }

    public async Task<IEnumerable<CatalogItem>> GetCatalogAsync(bool includeUnpublished = false)
    {
        var includeUnpublishedQuery = includeUnpublished ? "&includeUnpublished=true" : string.Empty;
        var uri = UriHelper.CombineUri(_settingsService.GatewayCatalogEndpointBase, $"{ApiUrlBase}/items?PageSize=100{includeUnpublishedQuery}&{ApiVersion}");

        var token = includeUnpublished ? await _identityService.GetAuthTokenAsync().ConfigureAwait(false) : string.Empty;
        var catalog = await _requestProvider.GetAsync<CatalogRoot>(uri, token).ConfigureAwait(false);

        if (catalog?.Data != null)
        {
            _fixUriService.FixCatalogItemPictureUri(catalog.Data);
            return catalog.Data;
        }

        return Enumerable.Empty<CatalogItem>();
    }

    public async Task<CatalogRoot> GetCatalogPageAsync(string? search, string? searchField, int? brandId, int? typeId, int pageIndex, int pageSize, bool includeUnpublished = false)
    {
        var query = new List<string>
        {
            $"PageSize={Math.Clamp(pageSize, 1, 100)}",
            $"PageIndex={Math.Max(0, pageIndex)}",
            ApiVersion
        };
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search.Trim())}");
        if (!string.IsNullOrWhiteSpace(searchField)) query.Add($"searchField={Uri.EscapeDataString(searchField.Trim())}");
        if (brandId is not null) query.Add($"brand={brandId.Value}");
        if (typeId is not null) query.Add($"type={typeId.Value}");
        if (includeUnpublished) query.Add("includeUnpublished=true");

        var uri = UriHelper.CombineUri(_settingsService.GatewayCatalogEndpointBase, $"{ApiUrlBase}/items?{string.Join("&", query)}");
        var token = includeUnpublished ? await _identityService.GetAuthTokenAsync().ConfigureAwait(false) : string.Empty;
        var page = await _requestProvider.GetAsync<CatalogRoot>(uri, token).ConfigureAwait(false)
            ?? new CatalogRoot { PageIndex = pageIndex, PageSize = pageSize, Data = new List<CatalogItem>() };
        if (page.Data is not null) _fixUriService.FixCatalogItemPictureUri(page.Data);
        return page;
    }

    public async Task<CatalogItem> GetCatalogItemAsync(int catalogItemId)
    {
        var uri = UriHelper.CombineUri(_settingsService.GatewayCatalogEndpointBase,
            $"{ApiUrlBase}/items/{catalogItemId}?{ApiVersion}");

        var catalogItem = await _requestProvider.GetAsync<CatalogItem>(uri).ConfigureAwait(false);

        if (catalogItem != null)
        {
            _fixUriService.FixCatalogItemPictureUri(new[] {catalogItem});
            return catalogItem;
        }

        return default!;
    }

    public async Task<IEnumerable<CatalogBrand>> GetCatalogBrandAsync()
    {
        var uri = UriHelper.CombineUri(_settingsService.GatewayCatalogEndpointBase, $"{ApiUrlBase}/catalogbrands?{ApiVersion}");

        var brands = await _requestProvider.GetAsync<IEnumerable<CatalogBrand>>(uri).ConfigureAwait(false);

        return brands?.ToArray() ?? Enumerable.Empty<CatalogBrand>();
    }

    public async Task<IEnumerable<CatalogType>> GetCatalogTypeAsync()
    {
        var uri = UriHelper.CombineUri(_settingsService.GatewayCatalogEndpointBase, $"{ApiUrlBase}/catalogtypes?{ApiVersion}");

        var types = await _requestProvider.GetAsync<IEnumerable<CatalogType>>(uri).ConfigureAwait(false);

        return types?.ToArray() ?? Enumerable.Empty<CatalogType>();
    }

    public async Task<CatalogItem> CreateCatalogItemAsync(CatalogItem item)
    {
        var uri = UriHelper.CombineUri(
            _settingsService.GatewayCatalogEndpointBase,
            $"{ApiUrlBase}/items?{ApiVersion}");
        var token = await _identityService.GetAuthTokenAsync().ConfigureAwait(false);
        var created = await _requestProvider.PostAsync<CatalogItem, CatalogItem>(uri, item, token).ConfigureAwait(false);
        return FixPictureUri(created);
    }

    public async Task<CatalogItem> UpdateCatalogItemAsync(CatalogItem item)
    {
        var uri = UriHelper.CombineUri(
            _settingsService.GatewayCatalogEndpointBase,
            $"{ApiUrlBase}/items/{item.Id}?{ApiVersion}");
        var token = await _identityService.GetAuthTokenAsync().ConfigureAwait(false);
        var updated = await _requestProvider.PutAsync(uri, item, token).ConfigureAwait(false);
        return FixPictureUri(updated);
    }

    public async Task DeleteCatalogItemAsync(int id)
    {
        var uri = UriHelper.CombineUri(
            _settingsService.GatewayCatalogEndpointBase,
            $"{ApiUrlBase}/items/{id}?{ApiVersion}");
        var token = await _identityService.GetAuthTokenAsync().ConfigureAwait(false);
        await _requestProvider.DeleteAsync(uri, token).ConfigureAwait(false);
    }

    public async Task<CatalogItem> UploadProductImageAsync(int id, PreparedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.OwnerType != ImageOwnerType.Product || image.OwnerId != id)
        {
            throw new ArgumentException("图片必须属于当前商品。", nameof(image));
        }

        var uri = UriHelper.CombineUri(
            _settingsService.GatewayCatalogEndpointBase,
            $"{ApiUrlBase}/items/{id}/pic?{ApiVersion}");
        await using var content = image.OpenReadStream();
        var token = await _identityService.GetAuthTokenAsync().ConfigureAwait(false);
        var updated = await _requestProvider.PutStreamAsync<CatalogItem>(
            uri,
            content,
            image.ContentType,
            new Dictionary<string, string>
            {
                ["X-Image-Variant"] = ImageSpecifications.Get(image.Size).KeySegment
            }, token).ConfigureAwait(false);
        return FixPictureUri(updated);
    }

    private CatalogItem FixPictureUri(CatalogItem item)
    {
        if (item is null)
        {
            return default!;
        }

        _fixUriService.FixCatalogItemPictureUri([item]);
        return item;
    }
}
