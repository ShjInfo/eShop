#nullable enable
using eShop.ClientApp.Models.Catalog;

using eShop.ClientApp.Services.Images;

namespace eShop.ClientApp.Services.Catalog;

public class CatalogMockService : ICatalogService
{
    private static readonly List<CatalogBrand> MockCatalogBrands =
        new() {new CatalogBrand {Id = 1, Brand = "微软 Azure"}, new CatalogBrand {Id = 2, Brand = "微软 Visual Studio"}};

    private static readonly List<CatalogType> MockCatalogTypes =
        new() {new CatalogType {Id = 1, Type = "马克杯", DisplayOrder = 20}, new CatalogType {Id = 2, Type = "T恤", DisplayOrder = 10}};

    private static readonly List<CatalogItem> MockCatalog =
        new()
        {
            new CatalogItem
            {
                Id = Common.Common.MockCatalogItemId01,
                PictureUri = "fake_product_01.png",
                Name = "冒险家 GPS 运动手表",
                Price = 199.99M,
                CatalogBrandId = 2,
                CatalogBrand = MockCatalogBrands[1],
                CatalogTypeId = 2,
                CatalogType = MockCatalogTypes[1],
                Description = "冒险家 GPS 运动手表坚固耐用，内置 GPS、高度计和指南针，可在各种地形中记录行程并辅助辨别方向。简洁的黑色外观搭配清晰易读的显示屏，兼顾实用性与日常穿戴，是户外探索的可靠装备。"
            },
            new CatalogItem
            {
                Id = Common.Common.MockCatalogItemId02,
                PictureUri = "fake_product_02.png",
                Name = "轻羽骑行头盔",
                Price = 129.99M,
                CatalogBrandId = 2,
                CatalogBrand = MockCatalogBrands[1],
                CatalogTypeId = 2,
                CatalogType = MockCatalogTypes[1],
                Description = "轻羽骑行头盔采用轻量耐用结构，配备可调节贴合系统和通风孔，长时间骑行依然舒适。醒目的绿色外观简洁利落，适合山地骑行、公路骑行及日常通勤。"
            },
            new CatalogItem
            {
                Id = Common.Common.MockCatalogItemId03,
                PictureUri = "fake_product_03.png",
                Name = "高山 45L 户外背包",
                Price = 129.00M,
                CatalogBrandId = 2,
                CatalogBrand = MockCatalogBrands[1],
                CatalogTypeId = 2,
                CatalogType = MockCatalogTypes[1],
                Description = "高山 45L 户外背包采用耐用面料和加固肩带，深蓝色外观简洁稳重。多分区收纳设计并设有水袋仓，能够有序容纳徒步装备；人体工学背板在长距离行走时提供稳定支撑和舒适体验。"
            },
            new CatalogItem
            {
                Id = Common.Common.MockCatalogItemId04,
                PictureUri = "fake_product_04.png",
                Name = "高山融合滑雪护目镜",
                Price = 79.99M,
                CatalogBrandId = 2,
                CatalogBrand = MockCatalogBrands[1],
                CatalogTypeId = 1,
                CatalogType = MockCatalogTypes[0],
                Description = "高山融合滑雪护目镜提供完整的紫外线防护和防雾镜片，帮助你在雪道上保持清晰视野。银色镜框搭配橙色镜片，配有可调节头带和柔软泡棉，佩戴稳固且舒适。"
            },
            new CatalogItem
            {
                Id = Common.Common.MockCatalogItemId05,
                PictureUri = "fake_product_05.png",
                Name = "高山峰羽绒服",
                Price = 249.99M,
                CatalogBrandId = 1,
                CatalogBrand = MockCatalogBrands[0],
                CatalogTypeId = 2,
                CatalogType = MockCatalogTypes[1],
                Description = "高山峰羽绒服专为严寒环境设计，采用高品质鹅绒填充，保暖轻盈。醒目的红色外观兼顾户外辨识度与简洁造型，并配有可拆卸风帽、可调节袖口和多个拉链口袋，从容应对低温天气。"
            }
        };

    public async Task<IEnumerable<CatalogItem>> GetCatalogAsync(bool includeUnpublished = false)
    {
        await Task.Delay(10);

        return MockCatalog;
    }

    public Task<CatalogRoot> GetCatalogPageAsync(string? search, string? searchField, int? brandId, int? typeId, int pageIndex, int pageSize, bool includeUnpublished = false)
    {
        IEnumerable<CatalogItem> query = MockCatalog;
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(c => c.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        if (brandId is not null) query = query.Where(c => c.CatalogBrandId == brandId.Value);
        if (typeId is not null) query = query.Where(c => c.CatalogTypeId == typeId.Value);
        var all = query.OrderBy(c => c.Name).ToArray();
        var data = all.Skip(Math.Max(0, pageIndex) * pageSize).Take(pageSize).ToList();
        return Task.FromResult(new CatalogRoot { PageIndex = pageIndex, PageSize = pageSize, Count = all.Length, Data = data });
    }

    public async Task<CatalogItem> GetCatalogItemAsync(int catalogItemId)
    {
        await Task.Delay(10);

        return MockCatalog.FirstOrDefault(x => x.Id == catalogItemId)!;
    }

    public async Task<IEnumerable<CatalogItem>> FilterAsync(int catalogBrandId, int catalogTypeId)
    {
        await Task.Delay(10);

        return MockCatalog
            .Where(
                c => c.CatalogBrandId == catalogBrandId &&
                     c.CatalogTypeId == catalogTypeId)
            .ToArray();
    }

    public async Task<IEnumerable<CatalogBrand>> GetCatalogBrandAsync()
    {
        await Task.Delay(10);

        return MockCatalogBrands;
    }

    public async Task<IEnumerable<CatalogType>> GetCatalogTypeAsync()
    {
        await Task.Delay(10);

        return MockCatalogTypes;
    }

    public async Task<CatalogItem> CreateCatalogItemAsync(CatalogItem item)
    {
        await Task.Delay(10);
        item.Id = MockCatalog.Count == 0 ? 1 : MockCatalog.Max(catalogItem => catalogItem.Id) + 1;
        ApplyNavigationProperties(item);
        MockCatalog.Add(item);
        return item;
    }

    public async Task<CatalogItem> UpdateCatalogItemAsync(CatalogItem item)
    {
        await Task.Delay(10);
        var index = MockCatalog.FindIndex(catalogItem => catalogItem.Id == item.Id);
        if (index < 0)
        {
            throw new InvalidOperationException($"找不到商品 {item.Id}。");
        }

        ApplyNavigationProperties(item);
        MockCatalog[index] = item;
        return item;
    }

    public async Task DeleteCatalogItemAsync(int id)
    {
        await Task.Delay(10);
        MockCatalog.RemoveAll(catalogItem => catalogItem.Id == id);
    }

    public async Task<CatalogItem> UploadProductImageAsync(int id, PreparedImage image)
    {
        await Task.Delay(10);
        ArgumentNullException.ThrowIfNull(image);
        if (image.OwnerType != ImageOwnerType.Product || image.OwnerId != id)
        {
            throw new ArgumentException("图片必须属于当前商品。", nameof(image));
        }

        var item = MockCatalog.FirstOrDefault(catalogItem => catalogItem.Id == id)
            ?? throw new InvalidOperationException($"找不到商品 {id}。");
        item.PictureFileName = image.ObjectKey;
        return item;
    }

    private static void ApplyNavigationProperties(CatalogItem item)
    {
        item.CatalogBrand = MockCatalogBrands.FirstOrDefault(brand => brand.Id == item.CatalogBrandId);
        item.CatalogType = MockCatalogTypes.FirstOrDefault(type => type.Id == item.CatalogTypeId);
    }
}
