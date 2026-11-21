using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Shop.FunctionalTests;

public sealed partial class ShopOpeningStockTests
{
    [TestMethod]
    public Task OpeningPolicyAllowsHistoryAndDraftPreparationButFreezesStockWrites() => WithShopAsync(async db=>
    {
        var product=await ProductAsync(db,10,4);
        var order=await OrderAsync(db);
        await ItemAsync(db,order,product,1);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0 WHERE Id=1");
        var builder=WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"ConnectionStrings:shopdb",db.ConnectionString}});
        var catalog=new ShopCatalogRepository(builder.Configuration,builder.Environment,Options.Create(new ShopStorageOptions()));
        var item=(await catalog.GetItemAsync((int)product,Ct,true))!;
        item.Name="期初前可维护资料";
        Assert.IsNotNull(await catalog.UpdateItemAsync((int)product,item,Ct));
        Assert.AreEqual(1L,(await ShopSales.GetOrdersAsync(db,null,null,null,null,null,null,0,20,Ct)).Count);
        var warehouse=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE Code='MAIN'");
        var request=new ShopInventoryAdjustmentRequest(warehouse,"opening-policy","test",[new(product,1,2)]);
        var denied=await Assert.ThrowsAsync<ShopOperationException>(()=>ShopInventory.AdjustAsync(db,request,Owner,Ct));
        Assert.AreEqual("inventory_not_enabled",denied.Type);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1 WHERE Id=1");
        item.Name="不得在核对时改动";
        await Assert.ThrowsAsync<ShopWritePausedException>(()=>catalog.UpdateItemAsync((int)product,item,Ct));
        await Assert.ThrowsAsync<ShopWritePausedException>(()=>ShopInventory.AdjustAsync(db,request,Owner,Ct));
        Assert.AreEqual(1L,(await ShopSales.GetOrdersAsync(db,null,null,null,null,null,null,0,20,Ct)).Count);
        Assert.AreEqual(10m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger"));
    });
}
