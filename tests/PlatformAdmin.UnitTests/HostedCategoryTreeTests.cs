using System.Net;
using System.Net.Http.Json;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task HostedCouponAndBundleListsRequireShopOwnership() => WithCommerceAsync(async (_, _, id, config) =>
    {
        await using var app = await TestAppAsync(selfHostingSettings: config.AsEnumerable());
        using var client = app.GetTestClient();
        var root = $"/api/hosted-shops/{id}/api";
        client.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        client.DefaultRequestHeaders.Add("X-Test-User", "customer");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(root + "/coupons")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.GetAsync(root + "/bundles")).StatusCode);

        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User", "shop-owner");
        var owner = (await Repository.GetShopOwnershipAsync(id, CancellationToken.None)).OwnerPersonGuid!.Value;
        client.DefaultRequestHeaders.Add("X-Test-Person", owner.ToString());
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(root + "/coupons")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(root + "/bundles")).StatusCode);
    });

    [TestMethod]
    public Task HostedCategoryTreeRoutesPersistParentsAndEnforceOwner()=>WithCommerceAsync(async(_,db,id,config)=>
    {
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());using var client=app.GetTestClient();
        var url=$"/api/hosted-shops/{id}/api/catalog/metadata/categories";
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");client.DefaultRequestHeaders.Add("X-Test-User","customer");
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync(url,new ShopMetadataEdit("服饰",0))).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
        var owner=(await Repository.GetShopOwnershipAsync(id,CancellationToken.None)).OwnerPersonGuid!.Value;client.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        var rootResponse=await client.PostAsJsonAsync(url,new ShopMetadataEdit("服饰",0));Assert.AreEqual(HttpStatusCode.OK,rootResponse.StatusCode);var root=(await rootResponse.Content.ReadFromJsonAsync<ShopMetadataFacet>())!;
        var childResponse=await client.PostAsJsonAsync(url,new ShopMetadataEdit("女装",root.Id));Assert.AreEqual(HttpStatusCode.OK,childResponse.StatusCode);var child=(await childResponse.Content.ReadFromJsonAsync<ShopMetadataFacet>())!;Assert.AreEqual(root.Id,child.ParentId);
        var tree=(await client.GetFromJsonAsync<ShopMetadataFacetPage>(url+"?pageSize=100"))!;Assert.AreEqual("服饰 / 女装",tree.Data.Single(x=>x.Id==child.Id).Path);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.PutAsJsonAsync(url+"/"+root.Id,new ShopMetadataEdit(root.Name,child.Id))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.DeleteAsync(url+"/"+root.Id)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(url+"/"+child.Id,new ShopMetadataEdit("女士服饰",0))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.DeleteAsync(url+"/"+root.Id)).StatusCode);
        tree=(await client.GetFromJsonAsync<ShopMetadataFacetPage>(url+"?pageSize=100"))!;Assert.AreEqual("女士服饰",tree.Data.Single(x=>x.Id==child.Id).Path);
        var copyRequest=new ShopCategoryCopyRequest(100,child.Id,"复制根",[new(100,null,"平台根"),new(101,100,"平台子类"),new(102,101,"平台叶子")]);
        var copyResponse=await client.PostAsJsonAsync(url+"/copy-tree",copyRequest);Assert.AreEqual(HttpStatusCode.OK,copyResponse.StatusCode);
        var copied=(await copyResponse.Content.ReadFromJsonAsync<ShopCategoryCopyResult>())!;Assert.AreEqual(3,copied.Count);
        tree=(await client.GetFromJsonAsync<ShopMetadataFacetPage>(url+"?pageSize=100"))!;
        Assert.AreEqual(child.Id,tree.Data.Single(x=>x.Id==copied.RootId).ParentId);Assert.IsTrue(tree.Data.Any(x=>x.Path=="女士服饰 / 复制根 / 平台子类 / 平台叶子"));
        client.DefaultRequestHeaders.Remove("X-Test-Person");client.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(url)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync(url+"/copy-tree",copyRequest)).StatusCode);
    });
}
