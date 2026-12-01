using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task PublicMallFiltersPublishingPaginatesAndImmediatelyHidesStoppedShop()=>WithCommerceAsync(async(commerce,db,id,config)=>{
        var ct=CancellationToken.None;
        await db.ExecuteAsync("INSERT INTO dbo.Product(Name,Price,StockQuantity,Published) SELECT '商城验收商品'||g,10,10,true FROM generate_series(1,26) g; INSERT INTO dbo.Product(Name,Price,Published) VALUES('未发布商城商品',1,false); INSERT INTO dbo.Product(Name,Price,Published,Deleted) VALUES('已删除商城商品',1,true,true)");
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());using var browser=app.GetTestClient();
        await db.ExecuteAsync("UPDATE dbo.Product SET CatalogTypeName='本店日用',CatalogBrandName='本店品牌' WHERE Published AND NOT Deleted; UPDATE dbo.Product SET CatalogTypeName='隐藏分类' WHERE NOT Published OR Deleted");
        var navigation=(await browser.GetFromJsonAsync<eShop.Shop.API.PublicShopNavigation>($"/api/public/mall/shops/{id}/navigation"))!;
        using(var catalog=await browser.GetAsync($"/api/public/mall/shops/{id}/catalog?pageIndex=0&pageSize=20")){
            Assert.AreEqual(HttpStatusCode.OK,catalog.StatusCode);var json=await catalog.Content.ReadAsStringAsync();
            using var document=System.Text.Json.JsonDocument.Parse(json);Assert.AreEqual(20,document.RootElement.GetProperty("data").GetArrayLength());
            Assert.IsFalse(json.Contains("supplier",StringComparison.OrdinalIgnoreCase));Assert.IsFalse(json.Contains("purchaseFields",StringComparison.OrdinalIgnoreCase));
        }
        using(var bundles=await browser.GetAsync($"/api/public/mall/shops/{id}/bundles"))Assert.AreEqual(HttpStatusCode.OK,bundles.StatusCode);
        var beforePoints=await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.MemberPointAccount");
        var points=await commerce.ReadMyPointsAsync(Guid.NewGuid(),ct);
        Assert.IsFalse(points.IsMember);Assert.AreEqual(0L,points.Balance);Assert.AreEqual(beforePoints,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.MemberPointAccount"));
        CollectionAssert.AreEqual(new[]{"本店日用"},navigation.Categories);CollectionAssert.AreEqual(new[]{"本店品牌"},navigation.Brands);
        Assert.HasCount(0,(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?shop={id}&category=别店分类"))!.Items);
        var first=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?afterShop={id}&q=商城"))!;
        Assert.HasCount(24,first.Items);Assert.IsNotNull(first.NextShopId);Assert.IsTrue(first.Items.All(p=>p.ShopId==id));
        Assert.IsFalse(first.Items.Any(p=>p.Name.StartsWith("未发布")||p.Name.StartsWith("已删除")));
        var next=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?afterShop={first.NextShopId}&afterProduct={first.NextProductId}&q=商城"))!;
        Assert.HasCount(2,next.Items);Assert.IsFalse(first.Items.Select(p=>p.ProductId).Intersect(next.Items.Select(p=>p.ProductId)).Any());
        await db.ExecuteAsync("UPDATE dbo.Product SET CatalogTypeName='户外装备',Tags=ARRAY['旅行'] WHERE Id=@id",new{id=first.Items[0].ProductId});
        var category=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?afterShop={id}&q="+Uri.EscapeDataString("户外")))!;
        Assert.HasCount(1,category.Items);Assert.AreEqual(first.Items[0].ProductId,category.Items[0].ProductId);
        var tag=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?afterShop={id}&q="+Uri.EscapeDataString("旅行")))!;
        Assert.HasCount(1,tag.Items);Assert.AreEqual(first.Items[0].ProductId,tag.Items[0].ProductId);
        var scoped=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?shop={id}&q=商城"))!;
        Assert.HasCount(24,scoped.Items);Assert.IsTrue(scoped.Items.All(p=>p.ShopId==id));
        var scopedNext=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?shop={id}&afterShop={scoped.NextShopId}&afterProduct={scoped.NextProductId}&q=商城"))!;
        Assert.HasCount(2,scopedNext.Items);Assert.IsNull(scopedNext.NextShopId);
        using var wrongCursor=await browser.GetAsync($"/api/public/mall/products?shop={id}&afterShop={id+1}");Assert.AreEqual(HttpStatusCode.BadRequest,wrongCursor.StatusCode);
        using var invalidShop=await browser.GetAsync("/api/public/mall/products?shop=0");Assert.AreEqual(HttpStatusCode.BadRequest,invalidShop.StatusCode);
        var now=DateTimeOffset.UtcNow;
        var variants=new eShop.Shop.API.ShopVariantConfiguration([],[],Offer:new(true,25,now.AddHours(-1),now.AddHours(1)),AllowsCoupons:true,
            TrialMode:"PayWhenSatisfied",HasPurchaseLottery:true,LotteryTerms:"订单完成后参与");
        await db.ExecuteAsync("UPDATE dbo.Product SET VariantConfiguration=CAST(@json AS jsonb) WHERE Id=@id",new{json=System.Text.Json.JsonSerializer.Serialize(variants),id=first.Items[0].ProductId});
        var promoted=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?afterShop={id}&q="+Uri.EscapeDataString("旅行")))!;
        Assert.IsNotNull(promoted.Items[0].Display);
        var display=eShop.ProductDisplay.ProductDisplayPresenter.Present(promoted.Items[0].Display!,now);
        Assert.AreEqual(7.5m,display.Price);Assert.IsTrue(display.HasActiveOffer);
        CollectionAssert.AreEquivalent(new[]{"券","尝","奖","限折"},display.Badges.Select(b=>b.Label).ToArray());
        Assert.AreEqual(now.AddHours(1).ToUnixTimeSeconds(),display.CountdownTarget!.Value.ToUnixTimeSeconds());
        using var invalid=await browser.GetAsync("/api/public/mall/products?afterShop=-1");Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        var current=(await Repository.GetManagedShopsAsync(id,ct)).Single();
        await Repository.SetShopStatusAsync(id,new(true,"测试停止运营",current.StatusRevision),Guid.NewGuid(),ct);
        var stopped=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?afterShop={id}&q=商城"))!;Assert.IsFalse(stopped.Items.Any(p=>p.ShopId==id));
        var scopedStopped=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?shop={id}"))!;Assert.HasCount(0,scopedStopped.Items);
        using var hidden=await browser.GetAsync($"/api/public/mall/shops/{id}/products/{first.Items[0].ProductId}");Assert.AreEqual(HttpStatusCode.Locked,hidden.StatusCode);
        using var image=await browser.GetAsync($"/api/shops/{id}/local-discovery/image/{first.Items[0].ProductId}");Assert.AreEqual(HttpStatusCode.Locked,image.StatusCode);
        current=(await Repository.GetManagedShopsAsync(id,ct)).Single();await Repository.SetShopStatusAsync(id,new(false,"测试恢复运营",current.StatusRevision),Guid.NewGuid(),ct);
        var restored=(await browser.GetFromJsonAsync<PublicMallPage>($"/api/public/mall/products?afterShop={id}&q=商城"))!;Assert.HasCount(24,restored.Items);
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false WHERE Id=@id",new{id=restored.Items[0].ProductId});
        using var unpublished=await browser.GetAsync($"/api/public/mall/shops/{id}/products/{restored.Items[0].ProductId}");Assert.AreEqual(HttpStatusCode.NotFound,unpublished.StatusCode);
        using var unpublishedImage=await browser.GetAsync($"/api/shops/{id}/local-discovery/image/{restored.Items[0].ProductId}");Assert.AreEqual(HttpStatusCode.NotFound,unpublishedImage.StatusCode);
    });
}
