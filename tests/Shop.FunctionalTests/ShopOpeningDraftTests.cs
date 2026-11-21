using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopOpeningStockTests
{
    [TestMethod]
    public Task DraftPhysicalCountIncludesPendingReservationAndBlocksShortage() => WithShopAsync(async db =>
    {
        var product=await ProductAsync(db,10,4);
        var order=await OrderAsync(db);
        await ItemAsync(db,order,product,2);
        await ReviewAsync(db,order,"Reserve");
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,ReadyFinance(draft with {Lines=draft.Lines.Select(l=>l with {Quantity=1,UnitCost=3,Confirmed=true}).ToArray()}),Owner,Ct);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct));
        saved=await ShopOpeningStockService.SaveDraftAsync(db,ReadyFinance(saved with {Lines=saved.Lines.Select(l=>l with {Quantity=5}).ToArray()}),Owner,Ct);
        var preview=await ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct);
        Assert.AreEqual(5m,preview.TotalQuantity);Assert.AreEqual(2m,preview.Preview.Single().QuantityReserved);
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct);
        Assert.AreEqual(3m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(0,(await ShopOpeningStockService.ReconcileAsync(db,Ct)).MismatchCount);
    });
    [TestMethod]
    public Task DraftPersistsBlanksWithoutChangingLiveInventoryAndRejectsStaleSave() => WithShopAsync(async db =>
    {
        var product=await ProductAsync(db,10,4);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        Assert.AreEqual(0L,draft.Revision);
        Assert.IsNull(draft.Lines.Single().Quantity);
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,draft,Owner,Ct);
        Assert.AreEqual(1L,saved.Revision);
        Assert.IsNull((await ShopOpeningStockService.GetDraftAsync(db,Ct)).Lines.Single().Quantity);
        Assert.AreEqual(10m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.IsFalse(await EnabledAsync(db));
        var stale=await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.SaveDraftAsync(db,draft,Owner,Ct));
        Assert.AreEqual(409,stale.StatusCode);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct));
    });

    [TestMethod]
    public Task DraftPreviewAndApplyUseCountedQuantityCostAndExplicitZeroExactlyOnce() => WithShopAsync(async db =>
    {
        var product=await ProductAsync(db,10,4);
        var empty=await ProductAsync(db,7,5);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        draft=draft with {Lines=draft.Lines.Select(l=>l with {Quantity=l.ProductId==product?8:0,UnitCost=3,Confirmed=true}).ToArray()};
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,ReadyFinance(draft),Owner,Ct);
        var preview=await ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct);
        Assert.AreEqual(8m,preview.TotalQuantity);Assert.AreEqual(24m,preview.TotalCost);
        Assert.AreEqual(10m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product",new{product}));
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1");
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct);
        Assert.IsTrue(await EnabledAsync(db));
        Assert.AreEqual(8m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@empty",new{empty}));
        Assert.AreEqual(3m,await db.ExecuteScalarAsync<decimal>("SELECT Cost FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(0,(await ShopOpeningStockService.ReconcileAsync(db,Ct)).MismatchCount);
        var repeated=await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct);
        Assert.AreEqual(0,repeated.ProductCount);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.SaveDraftAsync(db,saved,Owner,Ct));
    });

    [TestMethod]
    public Task DraftRejectsMissingProductsNegativeValuesAndUnconfirmedLines() => WithShopAsync(async db =>
    {
        await ProductAsync(db,10,4);
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.SaveDraftAsync(db,draft with {Lines=[]},Owner,Ct));
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.SaveDraftAsync(db,draft with {Lines=draft.Lines.Select(l=>l with {Quantity=-1}).ToArray()},Owner,Ct));
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,draft with {Lines=draft.Lines.Select(l=>l with {Quantity=0,UnitCost=0}).ToArray()},Owner,Ct);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.InventoryLedger"));
    });
}
