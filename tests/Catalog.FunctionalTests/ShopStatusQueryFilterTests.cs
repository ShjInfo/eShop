using System.Linq.Expressions;
using eShop.Catalog.API.Infrastructure;
using eShop.Catalog.API.Model;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;

namespace eShop.Catalog.FunctionalTests;

public class ShopStatusQueryFilterTests
{
    [Fact]
    public void StoppedShopHidesAllItsProductsWithoutChangingOtherShopsOrPublicationFlags()
    {
        var options = new DbContextOptionsBuilder<CatalogContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused", o => o.UseVector()).Options;
        using var context = new CatalogContext(options, new ConfigurationBuilder().Build())
        { CatalogItems = null!, CatalogBrands = null!, CatalogTypes = null! };
        var disabledShop = Guid.NewGuid();
        var otherShop = Guid.NewGuid();
        var first = new CatalogItem("first") { ShopKey = disabledShop, IsAvailable = true };
        var second = new CatalogItem("second") { ShopKey = disabledShop, IsAvailable = false };
        var other = new CatalogItem("other") { ShopKey = otherShop };
        var predicate = ((Expression<Func<CatalogItem, bool>>)context.Model.FindEntityType(typeof(CatalogItem))!.GetQueryFilter()!).Compile();
        context.DisabledShopKeys = [disabledShop];
        Assert.False(predicate(first));
        Assert.False(predicate(second));
        Assert.True(predicate(other));
        context.DisabledShopKeys = [];
        Assert.True(predicate(first));
        Assert.False(second.IsAvailable);
    }
}
