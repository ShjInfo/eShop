using eShop.Catalog.API.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.Catalog.FunctionalTests;
public sealed class CatalogCategoryTemplateSeedTests(CatalogApiFixture fixture):IClassFixture<CatalogApiFixture>
{
    [Fact]
    public async Task ReimportPreservesCategoryIdsHierarchyAndExistingRecords()
    {
        await using var scope=fixture.Services.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<CatalogContext>();
        var before=await db.CatalogTypes.OrderBy(c=>c.Id).Select(c=>new{c.Id,c.Type,c.ParentId}).ToListAsync();
        var computer=await db.CatalogTypes.SingleAsync(c=>c.Type=="电脑"&&c.ParentId==null);
        var group=await db.CatalogTypes.SingleAsync(c=>c.Type=="电脑整机"&&c.ParentId==computer.Id);
        Assert.True(await db.CatalogTypes.AnyAsync(c=>c.Type=="服务器/工作站"&&c.ParentId==group.Id));
        Assert.Equal(36,await db.CatalogTypes.CountAsync(c=>c.NavigationRow!=null));
        Assert.True(await db.CatalogBrands.AnyAsync(b=>b.Brand=="天梭"));
        await CatalogCategoryTemplateSeed.EnsureAsync(db);
        var after=await db.CatalogTypes.OrderBy(c=>c.Id).Select(c=>new{c.Id,c.Type,c.ParentId}).ToListAsync();
        Assert.Equal(before,after);
    }
}
