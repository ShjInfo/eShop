using Dapper;
using eShop.Shop.API;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task PosWebQuoteSharesCheckoutPricingWithoutCreatingAnyBusinessDocument()=>WithCommerceAsync(async(_,db,shop,_)=>{
        var owner=(await Repository.GetShopOwnershipAsync(shop,CancellationToken.None)).OwnerPersonGuid!.Value;
        var terminal=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.PosTerminal(TerminalKey,Name,Mode,WarehouseId,TaxRate,CreatedBy) SELECT @key,'网页核对测试','platform',Id,0,@owner FROM dbo.Warehouse ORDER BY Id LIMIT 1 RETURNING Id",new{key=Guid.NewGuid(),owner});
        var shift=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.PosShift(ShiftKey,TerminalId,OpenedBy,OpeningCash,BusinessDay) VALUES(@key,@terminal,@owner,0,CURRENT_DATE) RETURNING Id",new{key=Guid.NewGuid(),terminal,owner});
        var product=await db.ExecuteScalarAsync<long>("SELECT min(Id) FROM dbo.Product");
        var quantity=await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product",new{product});
        var stockRows=await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.InventoryLedger");
        var input=new PosCustomerCheckoutInput(Guid.NewGuid(),shift,"",[new(product,2)],0);
        var quote=await ShopPos.PrepareCustomerCheckoutAsync(db,owner,true,"platform",input,CancellationToken.None,preview:true);
        Assert.AreEqual("Preview",quote.State);Assert.AreEqual(20m,quote.Amount);Assert.HasCount(1,quote.Items);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosCustomerCheckout"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(quantity,await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product",new{product}));
        Assert.AreEqual(stockRows,await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.InventoryLedger"));
        var changed=await ShopPos.PrepareCustomerCheckoutAsync(db,owner,true,"platform",input with{Lines=[new(product,2,9m)]},CancellationToken.None,preview:true);
        Assert.AreEqual(18m,changed.Amount);Assert.AreEqual(10m,await db.ExecuteScalarAsync<decimal>("SELECT Price FROM dbo.Product WHERE Id=@product",new{product}));
        var error=await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopPos.PrepareCustomerCheckoutAsync(db,owner,true,"platform",input,CancellationToken.None));
        Assert.AreEqual(400,error.StatusCode);
    });
}
