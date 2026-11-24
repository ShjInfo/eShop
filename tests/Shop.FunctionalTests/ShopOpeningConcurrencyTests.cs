using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOpeningStockTests
{
    [TestMethod]
    public Task ConcurrentDraftSavesRejectTheStaleDeviceWithoutChangingAccounts() => WithShopAsync(async db =>
    {
        var product=await ProductAsync(db,10,4);
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        var connectionString=db.ConnectionString;
        var results=await Task.WhenAll(Save(8),Save(9));
        CollectionAssert.AreEquivalent(new[]{200,409},results);
        var saved=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        Assert.AreEqual(draft.Revision+1,saved.Revision);
        Assert.IsTrue(saved.Lines.Single().Quantity is 8 or 9);
        Assert.AreEqual(10m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.Voucher"));
        Assert.IsFalse(await EnabledAsync(db));

        async Task<int> Save(decimal quantity)
        {
            await using var worker=new NpgsqlConnection(connectionString);
            await worker.OpenAsync(Ct);
            try
            {
                await ShopOpeningStockService.SaveDraftAsync(worker,draft with {
                    Lines=draft.Lines.Select(l=>l with {Quantity=quantity,UnitCost=4,Confirmed=true}).ToArray()},Owner,Ct);
                return 200;
            }
            catch(ShopOperationException error)when(error.StatusCode==409){return 409;}
        }
    });
}
