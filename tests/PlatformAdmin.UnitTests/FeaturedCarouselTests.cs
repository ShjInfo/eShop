using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task FeaturedCarouselAllowsSeveralPhotosOfOneProduct()=>WithCommerceAsync(async(_,db,id,config)=>{
        var ct=CancellationToken.None;
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());
        var catalog=await app.Services.GetRequiredService<HostedShopRuntime>().OpenAsync(id,ct);
        var owner=(await Repository.GetShopOwnershipAsync(id,ct)).OwnerPersonGuid!.Value;
        var product=await db.ExecuteScalarAsync<int>("INSERT INTO dbo.Product(Name,Price,Published) VALUES('一件商品多张图片',10,true) RETURNING Id::int");
        var keys=new[]{Guid.NewGuid(),Guid.NewGuid()};
        foreach(var key in keys){using var pixels=new SKBitmap(64,64);pixels.Erase(key==keys[0]?SKColors.DarkGreen:SKColors.Blue);using var image=SKImage.FromBitmap(pixels);using var png=image.Encode(SKEncodedImageFormat.Png,100);using var stream=new MemoryStream(png.ToArray());await catalog.UploadGalleryImageAsync(product,key,stream,ct);}
        await catalog.SetGalleryAsync(product,new(keys,keys[0]),ct);
        var options=await catalog.ReadFeaturedOptionsAsync("一件商品多张图片",ct);
        CollectionAssert.AreEquivalent(keys,options.Select(x=>x.ImageKey!.Value).ToArray());
        var before=await catalog.ReadStorefrontAsync(true,ct);
        var slides=keys.Reverse().Select(key=>new StorefrontSlideSelection(product,key)).ToArray();
        var saved=await catalog.SaveFeaturedProductsAsync(owner,new(before.Revision,[product],slides),ct);
        CollectionAssert.AreEqual(keys.Reverse().ToArray(),saved.Slides.Select(x=>x.ImageKey!.Value).ToArray());
        var discovery=await catalog.ReadLocalDiscoveryAsync(ct);
        CollectionAssert.AreEqual(keys.Reverse().ToArray(),discovery.Featured.Select(x=>x.ImageKey!.Value).ToArray());
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(saved.Revision,[product],[slides[0],slides[0]]),ct))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(saved.Revision,[product],[new(product,Guid.NewGuid())]),ct))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(saved.Revision,[product],Enumerable.Repeat(slides[0],7).ToArray()),ct))).StatusCode);
        var settings=await catalog.SaveStorefrontAsync(owner,new(saved.Revision,"保留轮播图片",saved.ThemeColor,[product],saved.LogoKey,saved.CoverKey),ct);
        CollectionAssert.AreEqual(keys.Reverse().ToArray(),settings.Slides.Select(x=>x.ImageKey!.Value).ToArray());
        using var browser=app.GetTestClient();
        Assert.AreEqual(HttpStatusCode.OK,(await browser.GetAsync($"/api/shops/{id}/local-discovery/image/{product}/{keys[1]}")).StatusCode);
        await catalog.SetGalleryAsync(product,new([keys[0]],keys[0],[keys[1]]),ct);
        Assert.AreEqual(keys[0],(await catalog.ReadLocalDiscoveryAsync(ct)).Featured.Single().ImageKey);
        Assert.AreEqual(HttpStatusCode.NotFound,(await browser.GetAsync($"/api/shops/{id}/local-discovery/image/{product}/{keys[1]}")).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false WHERE Id=@product",new{product});
        Assert.HasCount(0,(await catalog.ReadLocalDiscoveryAsync(ct)).Featured);
        Assert.AreEqual(HttpStatusCode.NotFound,(await browser.GetAsync($"/api/shops/{id}/local-discovery/image/{product}/{keys[0]}")).StatusCode);
    });
    [TestMethod]
    public Task FeaturedCarouselUsesOwnerOrderLimitsAndCurrentPublishedImages()=>WithCommerceAsync(async(_,db,id,config)=>{
        var ct=CancellationToken.None;
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());
        var catalog=await app.Services.GetRequiredService<HostedShopRuntime>().OpenAsync(id,ct);
        var owner=(await Repository.GetShopOwnershipAsync(id,ct)).OwnerPersonGuid!.Value;
        var products=(await db.QueryAsync<int>("INSERT INTO dbo.Product(Name,Price,Published,CreatedOnUtc) SELECT '轮播测试'||g,10,true,now()-interval '100 days' FROM generate_series(1,7) g RETURNING Id::int")).ToArray();
        using var pixels=new SKBitmap(64,64);pixels.Erase(SKColors.DarkGreen);using var image=SKImage.FromBitmap(pixels);using var png=image.Encode(SKEncodedImageFormat.Png,100);
        foreach(var product in products){using var stream=new MemoryStream(png.ToArray());await catalog.SaveImageAsync(product,"catalog",stream,"image/png",ct);}
        var missing=await db.ExecuteScalarAsync<int>("INSERT INTO dbo.Product(Name,Price,Published) VALUES('没有轮播图片',10,true) RETURNING Id::int");
        var before=await catalog.ReadStorefrontAsync(true,ct);
        var order=products.Take(6).Reverse().ToArray();
        using var browser=app.GetTestClient();browser.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");browser.DefaultRequestHeaders.Add("X-Test-User","shop-owner");browser.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        using var saved=await browser.PutAsJsonAsync($"/api/hosted-shops/{id}/storefront/edit/featured-products",new StorefrontFeaturedSave(before.Revision,order));
        Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode,await saved.Content.ReadAsStringAsync());
        var current=(await saved.Content.ReadFromJsonAsync<StorefrontView>())!;
        CollectionAssert.AreEqual(order,current.Featured.Select(p=>p.Id).ToArray());
        var publicData=(await browser.GetFromJsonAsync<LocalShopDiscovery>($"/api/shops/{id}/local-discovery"))!;
        CollectionAssert.AreEqual(order,publicData.Featured.Select(p=>p.Id).ToArray());
        Assert.AreEqual(before.LogoKey,current.LogoKey);Assert.AreEqual(before.Announcement,current.Announcement);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(current.Revision,products),ct))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(current.Revision,[order[0],order[0]]),ct))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(current.Revision,[missing]),ct))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(current.Revision,[int.MaxValue]),ct))).StatusCode);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(before.Revision,order),ct))).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false WHERE Id=@id",new{id=order[0]});
        CollectionAssert.AreEqual(order.Skip(1).ToArray(),(await catalog.ReadLocalDiscoveryAsync(ct)).Featured.Select(p=>p.Id).ToArray());
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SaveFeaturedProductsAsync(owner,new(current.Revision,order),ct))).StatusCode);
        browser.DefaultRequestHeaders.Remove("X-Test-Person");browser.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());
        using var denied=await browser.PutAsJsonAsync($"/api/hosted-shops/{id}/storefront/edit/featured-products",new StorefrontFeaturedSave(current.Revision,[]));Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        await catalog.SaveFeaturedProductsAsync(owner,new(current.Revision,[]),ct);Assert.HasCount(0,(await catalog.ReadLocalDiscoveryAsync(ct)).Featured);
    });
}
