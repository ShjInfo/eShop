using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ProductTagsSupportSearchPagingAndLiteralWildcards()
    {
        var prefix="tags-"+Guid.NewGuid().ToString("N");
        await using var connection=new NpgsqlConnection(ConnectionString);
        foreach(var name in new[]{prefix+"A",prefix+"B",prefix+"%_"})
            await connection.ExecuteAsync("INSERT INTO dbo.ProductTag(Name) VALUES(@name)",new{name});
        var first=await Repository.GetProductTagsAsync(prefix,1,2,CancellationToken.None);
        var second=await Repository.GetProductTagsAsync(prefix,2,2,CancellationToken.None);
        Assert.AreEqual(3,first.TotalCount);Assert.HasCount(2,first.Items);Assert.HasCount(1,second.Items);
        Assert.IsFalse(first.Items.Select(x=>x.Id).Intersect(second.Items.Select(x=>x.Id)).Any());
        var literal=await Repository.GetProductTagsAsync("%_",1,50,CancellationToken.None);
        Assert.AreEqual(prefix+"%_",literal.Items.Single().Name);
        var invalid=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.GetProductTagsAsync(null,0,50,CancellationToken.None));
        Assert.AreEqual(400,invalid.StatusCode);
    }
    [TestMethod]
    public async Task ProductTagApiRequiresLiveAdministratorAndReturnsPagedResult()
    {
        await using var app=await TestAppAsync();using var client=app.GetTestClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/platform/product-tags")).StatusCode);
        var actor=await OwnerAsync();client.DefaultRequestHeaders.Add("X-Test-User","registered");
        client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/api/platform/product-tags")).StatusCode);
        await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING",new{actor});
        using var response=await client.GetAsync("/api/platform/product-tags?pageSize=1");
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);Assert.IsTrue(response.Headers.CacheControl!.NoStore);
        var page=(await response.Content.ReadFromJsonAsync<ProductTagPage>())!;Assert.AreEqual(1,page.PageSize);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.GetAsync("/api/platform/product-tags?pageSize=101")).StatusCode);
    }
}
