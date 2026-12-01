using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task PublicReviewsKeepPrivateIdentityOutAndRespectPublicationAndShopStatus()=>WithCommerceAsync(async(commerce,db,shop,config)=>{
        var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product LIMIT 1");
        await db.ExecuteAsync("UPDATE dbo.Product SET VariantConfiguration='{\"AllowsComments\":true,\"AllowsRatings\":true}'::jsonb");
        await commerce.SaveReviewAsync(product,Guid.NewGuid(),new("真实评价",5),CancellationToken.None);
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());using var browser=app.GetTestClient();
        var url=$"/api/public/mall/shops/{shop}/products/{product}/reviews";
        using var response=await browser.GetAsync(url);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var json=await response.Content.ReadAsStringAsync();var page=(await response.Content.ReadFromJsonAsync<StoreReviewPage>())!;
        Assert.HasCount(1,page.Items);Assert.IsNull(page.OwnReview);Assert.IsTrue(page.AllowsRatings);
        Assert.DoesNotContain("personId",json);Assert.DoesNotContain("subject",json);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await browser.GetAsync(url+"?page=-1")).StatusCode);
        Assert.AreNotEqual(HttpStatusCode.OK,(await browser.PutAsJsonAsync(url,new StoreReviewInput("游客不能保存",1))).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false");
        Assert.AreEqual(HttpStatusCode.NotFound,(await browser.GetAsync(url)).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=true,VariantConfiguration='{\"AllowsComments\":false,\"AllowsRatings\":true}'::jsonb");
        page=(await browser.GetFromJsonAsync<StoreReviewPage>(url))!;Assert.IsFalse(page.AllowsComments);Assert.IsFalse(page.AllowsRatings);Assert.HasCount(1,page.Items);
        var current=(await Repository.GetManagedShopsAsync(shop,CancellationToken.None)).Single();
        await Repository.SetShopStatusAsync(shop,new(true,"测试停止运营",current.StatusRevision),Guid.NewGuid(),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Locked,(await browser.GetAsync(url)).StatusCode);
    });
}
