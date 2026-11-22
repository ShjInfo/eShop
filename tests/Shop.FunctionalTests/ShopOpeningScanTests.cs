using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOpeningStockTests
{
    private static Task<string> ScanBusinessSnapshot(NpgsqlConnection db)=>db.ExecuteScalarAsync<string>("""
        SELECT concat((SELECT jsonb_agg(to_jsonb(s))::text FROM dbo.ShopInstance s),':',
            (SELECT COALESCE(jsonb_agg(to_jsonb(a) ORDER BY Id)::text,'') FROM dbo.DocumentAudit a),':',
            (SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY Id)::text,'') FROM dbo.FundTransaction t),':',
            (SELECT COALESCE(jsonb_agg(to_jsonb(v) ORDER BY Id)::text,'') FROM dbo.Voucher v),':',
            (SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY Id)::text,'') FROM dbo.Product p),':',
            (SELECT COALESCE(jsonb_agg(to_jsonb(l) ORDER BY Id)::text,'') FROM dbo.InventoryLedger l))
        """);

    [TestMethod]
    public Task OpeningScanIsReadOnlyAndOwnerScopedEvenInMaintenance() => WithShopAsync(async db=>
    {
        await ProductAsync(db,5,2);
        var before=await ScanBusinessSnapshot(db);
        var date=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));date=new(date.Year,date.Month,1);
        var scan=await ShopOpeningStockService.ScanAsync(db,date,Ct);
        Assert.AreEqual("NewOpening",scan.Path);Assert.IsFalse(scan.BlocksActivation);
        Assert.AreEqual(1,scan.ProductCount);Assert.AreEqual(0L,scan.DraftRevision);
        Assert.IsTrue(scan.Issues.Any(i=>i.Code=="STOCK"&&i.Severity=="Confirm"));
        await ShopOpeningStockService.ScanAsync(db,date,Ct);
        Assert.AreEqual(before,await ScanBusinessSnapshot(db));
        var builder=WebApplication.CreateSlimBuilder();builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,FixtureAuthentication>("Fixture",null);
        builder.Services.AddAuthorization();await using var app=builder.Build();app.UseAuthentication();app.UseAuthorization();
        var repository=new ShopOperationsRepository(db.ConnectionString);app.MapShopOpeningStock(_=>repository);await app.StartAsync(Ct);
        using var client=app.GetTestClient();const string url="/api/shop/inventory/opening/scan";
        using(var anonymous=await client.GetAsync(url,Ct))Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Person",Viewer.ToString());
        using(var viewer=await client.GetAsync(url,Ct))Assert.AreEqual(HttpStatusCode.Forbidden,viewer.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Person");client.DefaultRequestHeaders.Add("X-Test-Person",Owner.ToString());
        using(var owner=await client.GetAsync(url,Ct))Assert.AreEqual(HttpStatusCode.OK,owner.StatusCode);
        Assert.AreEqual(before,await ScanBusinessSnapshot(db));
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        draft=ReadyFinance(draft with {Lines=draft.Lines.Select(l=>l with {Quantity=5,UnitCost=2,Confirmed=true}).ToArray()});
        await ShopOpeningStockService.SaveDraftAsync(db,draft,Owner,Ct);
        var savedBefore=await ScanBusinessSnapshot(db);var ready=await ShopOpeningStockService.ScanAsync(db,date,Ct);
        Assert.IsFalse(ready.BlocksActivation);Assert.IsFalse(ready.Issues.Any(i=>i.Severity=="Confirm"));
        Assert.IsTrue(ready.Issues.Any(i=>i.Code=="FUND_CUTOFF"&&i.Severity=="Pass"));
        Assert.AreEqual(savedBefore,await ScanBusinessSnapshot(db));
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2");
        var maintained=await ShopOpeningStockService.ScanAsync(db,date,Ct);
        Assert.IsTrue(maintained.BlocksActivation);Assert.IsTrue(maintained.Issues.Any(i=>i.Code=="READ_ONLY"));
    });

    [TestMethod]
    public Task OpeningScanSplitsFundsAtShanghaiMidnightAndKeepsInactiveBalances() => WithShopAsync(async db=>
    {
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));var date=new DateOnly(today.Year,today.Month,1);
        var boundary=DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue).AddHours(-8),DateTimeKind.Utc);
        var account=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        foreach(var row in new[]{new {at=boundary.AddSeconds(-1),direction=1,amount=20m,balance=20m},new {at=boundary,direction=1,amount=100m,balance=120m},new {at=boundary.AddSeconds(1),direction=2,amount=10m,balance=110m}})
            await db.ExecuteAsync("""
                INSERT INTO dbo.FundTransaction(TransactionKey,FundAccountId,Direction,Amount,SourceType,SourceId,OccurredOnUtc,IdempotencyKey,CreatedBy,BalanceAfter)
                VALUES(gen_random_uuid(),@account,CAST(@direction AS smallint),@amount,'ManualReceipt',gen_random_uuid(),@at,gen_random_uuid()::text,@owner,@balance)
                """,new {account,row.direction,row.amount,row.at,row.balance,owner=Owner});
        await db.ExecuteAsync("UPDATE dbo.FundAccount SET IsActive=false WHERE Id=@account",new{account});
        var before=await ScanBusinessSnapshot(db);var scan=await ShopOpeningStockService.ScanAsync(db,date,Ct);
        var fund=scan.Funds.Single(f=>f.AccountId==account);
        Assert.AreEqual(20m,fund.RecordedBefore);Assert.AreEqual(100m,fund.IncomeAfter);Assert.AreEqual(10m,fund.ExpenseAfter);
        Assert.AreEqual(110m,fund.CurrentBalance);Assert.AreEqual(1,fund.BeforeCount);Assert.AreEqual(2,fund.AfterCount);
        Assert.AreEqual("ExistingBusiness",scan.Path);Assert.IsTrue(scan.BlocksActivation);
        Assert.IsTrue(scan.Issues.Any(i=>i.Code=="INACTIVE_FUNDS"));Assert.AreEqual(before,await ScanBusinessSnapshot(db));
    });

    [TestMethod]
    public Task OpeningScanFlagsReceiptRemarkWithoutAssumingCapitalAndDoesNotDoubleCountVoucherLines() => WithShopAsync(async db=>
    {
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
        var account=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        await ShopFunds.RecordManualAsync(db,Owner,1,"scan-receipt",new(Guid.NewGuid(),account,100000,Remark:"投入本金"),Ct);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1");
        var before=await ScanBusinessSnapshot(db);var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var scan=await ShopOpeningStockService.ScanAsync(db,new(today.Year,today.Month,1),Ct);
        Assert.AreEqual(1,scan.AfterVoucherCount);Assert.AreEqual(2,scan.Vouchers.Length);
        Assert.AreEqual(1,scan.Vouchers.Select(v=>v.VoucherKey).Distinct().Count());
        Assert.IsTrue(scan.Issues.Any(i=>i.Code=="VOUCHER_NATURE"&&i.Action=="Vouchers"&&i.Severity=="Confirm"));
        Assert.IsTrue(scan.Issues.Any(i=>i.Code=="EXISTING_BUSINESS"&&i.Severity=="Blocker"));
        Assert.IsTrue(scan.Vouchers.Any(v=>v.AccountCode=="1122"&&v.Credit==100000));
        Assert.IsTrue(scan.Vouchers.All(v=>v.Memo=="投入本金"));
        Assert.AreEqual(before,await ScanBusinessSnapshot(db));Assert.IsFalse(await EnabledAsync(db));
    });
}
