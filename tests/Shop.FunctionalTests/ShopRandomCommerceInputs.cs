using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private const string PhysicalCatalogPath = "/api/hosted-shops/1/api/catalog/items";

    private Random CommerceRandom(string category)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_COMMERCE_SEED");
        var seed = configured is null ? 41017 : int.Parse(configured, CultureInfo.InvariantCulture);
        var categoryKey = category.Aggregate(0, (key, character) => key * 31 + character);
        TestContext.WriteLine($"COMMERCE_SEED\t{category}\t{seed}");
        return new Random(unchecked(seed * 31 + categoryKey));
    }

    private static decimal RandomPrice(Random random, int minimumCents, int maximumCents) =>
        random.Next(minimumCents, maximumCents + 1) / 100m;

    private async Task<int> CreateStockedDraftAsync(HttpClient api, string name, decimal price, long warehouse, int stock)
    {
        var productKey = Guid.NewGuid();
        using var created = await SendAsync(api,HttpMethod.Post,PhysicalCatalogPath,Owner,
            new {productKey,name,price,published=false});
        Assert.AreEqual(HttpStatusCode.OK,created.StatusCode,await created.Content.ReadAsStringAsync(Ct));
        var product = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = product.GetProperty("id").GetInt32();
        Assert.IsFalse(product.GetProperty("published").GetBoolean());
        using var adjustment = await SendAsync(api,HttpMethod.Post,"/api/hosted-shops/1/api/shop/inventory/adjustments",Owner,
            new ShopInventoryAdjustmentRequest(warehouse,Guid.NewGuid().ToString("N"),"隔离验收补货",[new(id,stock,3m)]));
        Assert.AreEqual(HttpStatusCode.OK,adjustment.StatusCode,await adjustment.Content.ReadAsStringAsync(Ct));
        return id;
    }

    private async Task PublishPhysicalDraftAsync(HttpClient api, string category, long id, Guid buyer, decimal price)
    {
        var path = $"{PhysicalCatalogPath}/{id}";
        using var draftRead = await SendAsync(api,HttpMethod.Get,path,buyer);
        Assert.AreEqual(HttpStatusCode.NotFound,draftRead.StatusCode);
        using var forbidden = await SendAsync(api,HttpMethod.Post,path+"/publish",buyer);
        Assert.AreEqual(HttpStatusCode.Forbidden,forbidden.StatusCode);
        using var blocked = await SendAsync(api,HttpMethod.Put,"/api/hosted-shops/1/commerce/cart",buyer,
            new {productId=id,quantity=1,expectedRevision=0});
        Assert.AreEqual(HttpStatusCode.Conflict,blocked.StatusCode);
        using var published = await SendAsync(api,HttpMethod.Post,path+"/publish",Owner);
        Assert.AreEqual(HttpStatusCode.NoContent,published.StatusCode,await published.Content.ReadAsStringAsync(Ct));
        using var publicRead = await SendAsync(api,HttpMethod.Get,path,buyer);
        Assert.AreEqual(HttpStatusCode.OK,publicRead.StatusCode,await publicRead.Content.ReadAsStringAsync(Ct));
        var offer = await publicRead.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.IsTrue(offer.GetProperty("published").GetBoolean());
        Assert.AreEqual(price,offer.GetProperty("price").GetDecimal());
        TestContext.WriteLine($"COMMERCE_PUBLISHED\t{category}\t{id}\t{offer.GetProperty("productKey").GetGuid()}\t{price:F2}");
    }
}
