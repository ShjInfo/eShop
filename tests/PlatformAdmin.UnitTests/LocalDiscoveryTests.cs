using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task LocalNeedsUsePublishedProductsRealOffersAndResolveSearchToTheOwningShop()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        var ct=CancellationToken.None;var now=DateTimeOffset.UtcNow;
        var variants=new ShopVariantConfiguration([],[],Offer:new(true,10,now.AddDays(-1),now.AddDays(5)),HasPurchaseLottery:true,LotteryTerms:"购买后参与，奖项条件见店内公示");
        var product=await db.ExecuteScalarAsync<int>("INSERT INTO dbo.Product(Name,Price,StockQuantity,Published,CatalogTypeName,VariantConfiguration) VALUES('本地优惠纸巾',12,100,true,'日用品',CAST(@document AS jsonb)) RETURNING Id::int",new{document=JsonSerializer.Serialize(variants)});
        await db.ExecuteAsync("INSERT INTO dbo.Product(Name,Price,StockQuantity,Published,CatalogTypeName,VariantConfiguration) VALUES('未发布纸巾',1,100,false,'日用品',CAST(@document AS jsonb))",new{document=JsonSerializer.Serialize(variants)});
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());
        var catalog=await app.Services.GetRequiredService<HostedShopRuntime>().OpenAsync(id,ct);
        var discovery=await catalog.ReadLocalDiscoveryAsync(ct);
        var item=discovery.Items.Single(p=>p.Id==product);Assert.IsTrue(item.DailyDeal);Assert.IsTrue(item.Lottery);Assert.IsTrue(item.NewOrSpecial);Assert.AreEqual("CNY",discovery.CurrencyCode);
        Assert.IsFalse(discovery.Items.Any(p=>p.Name=="未发布纸巾"));
        var matching=await catalog.ReadMatchingPublicProductNamesAsync("纸巾",ct);Assert.Contains("本地优惠纸巾",matching);Assert.DoesNotContain("未发布纸巾",matching);
        using var browser=app.GetTestClient();
        using var response=await browser.GetAsync("/api/shops/nearby/public?lat=31.2&lng=121.4&radiusMeters=1000&q="+Uri.EscapeDataString("纸巾"));
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        var page=(await response.Content.ReadFromJsonAsync<NearbyShopPage>())!;Assert.IsTrue(page.Items.Any(shop=>shop.Id==id&&shop.MatchingProducts!.Contains("本地优惠纸巾")));
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false WHERE Id=@product",new{product});
        Assert.IsFalse((await catalog.ReadLocalDiscoveryAsync(ct)).Items.Any(p=>p.Id==product));
    });
}
