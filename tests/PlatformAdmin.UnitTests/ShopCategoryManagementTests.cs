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
    private static async Task<int> NewCategoryAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        return await connection.ExecuteScalarAsync<int>("""
            INSERT INTO dbo.ShopCategory(Name,SubjectToAcl,LimitedToStores,Published,Deleted,DisplayOrder,CreatedOnUtc,UpdatedOnUtc)
            VALUES('分类编辑测试',false,false,true,false,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP) RETURNING Id
            """);
    }

    [TestMethod]
    public async Task CategoryEditingPersistsAndUpdatesApplicantOptions()
    {
        var id = await NewCategoryAsync();
        var original = (await Repository.GetManagedShopCategoriesAsync(CancellationToken.None)).Single(x => x.Id == id);
        var edited = await Repository.UpdateShopCategoryAsync(id, new("  新的分类名称  ", "说明", false, 17, original.UpdatedOnUtc), CancellationToken.None);
        Assert.AreEqual("新的分类名称", edited.Name);
        Assert.AreEqual("说明", edited.Description);
        Assert.AreEqual(17, edited.DisplayOrder);
        Assert.IsFalse(edited.Published);
        Assert.IsFalse((await Repository.GetApplicationCategoriesAsync(CancellationToken.None)).Any(x => x.Id == id));
        var published = await Repository.UpdateShopCategoryAsync(id, new(edited.Name, edited.Description, true, 17, edited.UpdatedOnUtc), CancellationToken.None);
        Assert.IsTrue((await Repository.GetApplicationCategoriesAsync(CancellationToken.None)).Any(x => x.Id == published.Id && x.Name == published.Name));
        var conflict = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            Repository.UpdateShopCategoryAsync(id, new("过期修改", null, true, 0, original.UpdatedOnUtc), CancellationToken.None));
        Assert.AreEqual(409, conflict.StatusCode);
    }

    [TestMethod]
    public async Task CategoryEditingRejectsInvalidFieldsAndMissingCategory()
    {
        foreach (var request in new[] {
            new UpdateShopCategory(" ", null, true, 0, DateTime.UtcNow),
            new UpdateShopCategory(new string('a',201), null, true, 0, DateTime.UtcNow),
            new UpdateShopCategory("有效名称", new string('a',4001), true, 0, DateTime.UtcNow),
            new UpdateShopCategory("有效名称", null, true, -1, DateTime.UtcNow) })
        {
            var error = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Repository.UpdateShopCategoryAsync(int.MaxValue, request, CancellationToken.None));
            Assert.AreEqual(400, error.StatusCode);
        }
        var missing = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            Repository.UpdateShopCategoryAsync(int.MaxValue, new("有效名称", null, true, 0, DateTime.UtcNow), CancellationToken.None));
        Assert.AreEqual(404, missing.StatusCode);
    }

    [TestMethod]
    public async Task CategoryApiRequiresLivePlatformAdminAndSupportsEditing()
    {
        await using var app = await TestAppAsync();
        using var client = app.GetTestClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/platform/shop-categories/")).StatusCode);
        var actor = await OwnerAsync();
        client.DefaultRequestHeaders.Add("X-Test-User", "registered");
        client.DefaultRequestHeaders.Add("X-Test-Person", actor.ToString());
        var id = await NewCategoryAsync();
        var original = (await Repository.GetManagedShopCategoriesAsync(CancellationToken.None)).Single(x => x.Id == id);
        var request = new UpdateShopCategory("接口修改分类", "测试说明", false, 9, original.UpdatedOnUtc);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync("/api/platform/shop-categories/")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/platform/shop-categories/{id}", request)).StatusCode);
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING", new { actor });
        var list = await client.GetFromJsonAsync<List<ManagedShopCategory>>("/api/platform/shop-categories/");
        Assert.IsTrue(list!.Any(x => x.Id == id));
        using var update = await client.PutAsJsonAsync($"/api/platform/shop-categories/{id}", request);
        Assert.AreEqual(HttpStatusCode.OK, update.StatusCode);
        Assert.AreEqual(request.Name, (await update.Content.ReadFromJsonAsync<ManagedShopCategory>())!.Name);
        Assert.AreEqual(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/platform/shop-categories/{id}", request)).StatusCode);
    }
}
