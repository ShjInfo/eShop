using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task MultiplePosTerminalsSellIndependentlyAndStaleCloseCannotDiscardReceipts() => WithApiAsync(async(db,client,_)=>
    {
        const string path="/api/shop/pos";
        var warehouse=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('Multi POS fixture',10,true) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountingPeriod(Year,Month)
            VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int)
            ON CONFLICT DO NOTHING;
            SELECT dbo.inventory_post(@product,@warehouse,20,3,'Initial',gen_random_uuid(),NULL,'multi-pos-fixture',NULL,NULL);
            """,new{product,warehouse});
        var a=await Read<PosTerminal>(HttpMethod.Post,"/terminals",new PosTerminalInput(Guid.NewGuid(),"POS A",warehouse),"terminal-a");
        var b=await Read<PosTerminal>(HttpMethod.Post,"/terminals",new PosTerminalInput(Guid.NewGuid(),"POS B",warehouse),"terminal-b");
        var shifts=await Task.WhenAll(
            Read<PosShift>(HttpMethod.Post,"/shifts",new PosOpenShift(Guid.NewGuid(),a.Id,0),"open-a"),
            Read<PosShift>(HttpMethod.Post,"/shifts",new PosOpenShift(Guid.NewGuid(),b.Id,0),"open-b"));
        Assert.AreNotEqual(shifts[0].Id,shifts[1].Id);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosShift WHERE ClosedOnUtc IS NULL"));
        var stale=await Read<PosShiftSummary>(HttpMethod.Get,$"/shifts/{shifts[0].Id}/summary");
        await Task.WhenAll(Sell(shifts[0].Id,"sale-a"),Sell(shifts[1].Id,"sale-b"));
        var closePath=$"/shifts/{shifts[0].Id}/close";
        await ExpectAsync(client,HttpMethod.Post,path+closePath,Owner,HttpStatusCode.Conflict,
            new PosCloseShift(10,0,null,0,stale.Revision),"stale-close");
        await ExpectAsync(client,HttpMethod.Post,path+closePath,Owner,HttpStatusCode.Conflict,
            new PosCloseShift(10,0,null,0),"unreviewed-close");
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosShiftCloseSnapshot"));
        var current=await Read<PosShiftSummary>(HttpMethod.Get,$"/shifts/{shifts[0].Id}/summary");
        Assert.AreNotEqual(stale.Revision,current.Revision);
        Assert.AreEqual(10m,current.ExpectedCash);
        var close=new PosCloseShift(10,0,null,0,current.Revision);
        var responses=await Task.WhenAll(
            SendAsync(client,HttpMethod.Post,path+closePath,close,"close-a-1",Owner),
            SendAsync(client,HttpMethod.Post,path+closePath,close,"close-a-2",Owner));
        try{CollectionAssert.AreEquivalent(new[]{HttpStatusCode.OK,HttpStatusCode.Conflict},responses.Select(r=>r.StatusCode).ToArray());}
        finally{foreach(var response in responses)response.Dispose();}
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosShiftCloseSnapshot"));
        await ExpectAsync(client,HttpMethod.Post,path+"/sales",Owner,HttpStatusCode.Conflict,Sale(shifts[0].Id),"after-close");
        await Sell(shifts[1].Id,"sale-b-again");
        Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(17m,await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product AND WarehouseId=@warehouse",new{product,warehouse}));
        var bReview=await Read<PosShiftSummary>(HttpMethod.Get,$"/shifts/{shifts[1].Id}/summary");
        Assert.AreEqual(20m,bReview.ExpectedCash);
        var handoverPath=$"/shifts/{shifts[1].Id}/handover";
        var handover=new PosShiftHandover(Guid.NewGuid(),new(20,0,null,0,bReview.Revision),null,null);
        var exchanged=await Read<PosShiftHandoverResult>(HttpMethod.Post,handoverPath,handover,"handover-b");
        var replay=await Read<PosShiftHandoverResult>(HttpMethod.Post,handoverPath,handover,"handover-b");
        Assert.AreEqual(exchanged.Opened.Id,replay.Opened.Id);
        Assert.AreEqual(b.Id,exchanged.Opened.TerminalId);
        Assert.AreEqual(20m,exchanged.Opened.OpeningCash);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosShiftCloseSnapshot"));
        Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosShift"));

        async Task ExpectAsync(HttpClient c,HttpMethod method,string route,Guid actor,HttpStatusCode status,object body,string key)
        {
            using var response=await SendAsync(c,method,route,body,key,actor);
            Assert.AreEqual(status,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
        }
        PosSaleInput Sale(long shift)=>new(Guid.NewGuid(),shift,[new(product,1)],new("Manual","Cash",10));
        Task<PosReceipt> Sell(long shift,string key)=>Read<PosReceipt>(HttpMethod.Post,"/sales",Sale(shift),key);
        async Task<T> Read<T>(HttpMethod method,string route,object? body=null,string? key=null)
        {
            using var response=await SendAsync(client,method,path+route,body,key,Owner);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });
}
