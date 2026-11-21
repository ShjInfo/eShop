using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private sealed record StoreCouponClaim(string Code, Guid RequestKey);
    private sealed record StoreCouponGrant(string Code, DateTime ExpiresOnUtc);

    private sealed record CouponHistoryGrant(string Code, string Status, CouponHistoryUse[] History);
    private sealed record CouponHistoryUse(string OrderNumber, decimal Discount, DateTime UsedOnUtc, DateTime? RestoredOnUtc);

    [TestMethod]
    public Task ClaimedCouponRulesRaceAndFullRefund() => WithShopsAsync(async fixture =>
    {
        await using var host = await OpenHostedAsync(fixture);
        using var client = host.GetTestClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var (product, warehouse) = await SeedRealTimeProductAsync(db, 12);
        var otherProduct = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price) VALUES('Outside',10) RETURNING Id");
        const string root = "/api/hosted-shops/1";
        const string pos = root + "/api/shop/pos";
        const string claimPath = root + "/commerce/coupons/claim";
        var customer = Guid.NewGuid();
        var identity = await Read<PosMemberIdentity>(HttpMethod.Post, "/api/pos-orders/1/member", customer, null);
        var shopId = await db.ExecuteScalarAsync<int>("SELECT GlobalShopId FROM dbo.ShopInstance");
        var terminal = await Read<PosTerminal>(HttpMethod.Post, pos + "/terminals", Owner, new PosTerminalInput(Guid.NewGuid(),"F6",warehouse),"terminal");
        var shift = await Read<PosShift>(HttpMethod.Post, pos + "/shifts", Owner, new PosOpenShift(Guid.NewGuid(),terminal.Id,0),"shift");
        var now = DateTimeOffset.UtcNow;
        var rule = new PosCouponCampaign("F6-CLAIM", "F6 测试券", false, 2, shopId, [product], [], 15, 2, 1,
            now.AddMinutes(-10), now.AddHours(1));
        await Read<long>(HttpMethod.Post, pos + "/coupons/campaigns", Owner, rule, "campaign");
        var claim = new StoreCouponClaim(rule.Code, Guid.NewGuid());
        var grant = await Read<StoreCouponGrant>(HttpMethod.Post, claimPath, customer, claim);
        Assert.AreEqual(grant, await Read<StoreCouponGrant>(HttpMethod.Post, claimPath, customer, claim));
        await Reject(HttpMethod.Post, claimPath, customer, claim with { RequestKey = Guid.NewGuid() }, HttpStatusCode.Conflict);
        Assert.HasCount(1, await Read<StoreCouponGrant[]>(HttpMethod.Get, root + "/commerce/coupons", customer, null));
        Assert.IsEmpty(await Read<StoreCouponGrant[]>(HttpMethod.Get, root + "/commerce/coupons", Guid.NewGuid(), null));
        var secondIdentity = await Read<PosMemberIdentity>(HttpMethod.Post, "/api/pos-orders/2/member", customer, null);
        var secondConnection = new NpgsqlConnectionStringBuilder(fixture.FirstShop) { Database = fixture.Prefix + "_0000000002" };
        await using var otherShop = new NpgsqlConnection(secondConnection.ConnectionString);
        var (secondProduct, _) = await SeedRealTimeProductAsync(otherShop, 2);
        await Reject(HttpMethod.Post, "/api/hosted-shops/2/api/shop/pos/coupons/quote", OtherOwner,
            new PosCouponQuote(grant.Code,secondIdentity.MemberCode,[new(secondProduct,2)]), HttpStatusCode.Conflict);

        await Reject(HttpMethod.Post, pos + "/coupons/quote", Owner, new PosCouponQuote(grant.Code,identity.MemberCode,[new(otherProduct,2)]), HttpStatusCode.Conflict);
        await Reject(HttpMethod.Post, pos + "/coupons/quote", Owner, new PosCouponQuote(grant.Code,identity.MemberCode,[new(product,1),new(otherProduct,1)]), HttpStatusCode.Conflict);
        await db.ExecuteAsync("UPDATE dbo.ShopCouponClaimRule SET ExpiresOnUtc=now()-interval '1 minute'");
        await Reject(HttpMethod.Post, pos + "/coupons/quote", Owner, new PosCouponQuote(grant.Code,identity.MemberCode,[new(product,2)]), HttpStatusCode.Conflict);
        await db.ExecuteAsync("UPDATE dbo.ShopCouponClaimRule SET ExpiresOnUtc=now()+interval '1 hour'");
        await db.ExecuteAsync("UPDATE dbo.ShopCouponClaimRule SET AllowedShopId=@other", new { other = shopId+1 });
        await Reject(HttpMethod.Post, pos + "/coupons/quote", Owner, new PosCouponQuote(grant.Code,identity.MemberCode,[new(product,2)]), HttpStatusCode.Conflict);
        await db.ExecuteAsync("UPDATE dbo.ShopCouponClaimRule SET AllowedShopId=@shopId", new { shopId });
        var category = await db.ExecuteScalarAsync<int>("SELECT CatalogTypeId FROM dbo.Product WHERE Id=@product", new { product });
        await db.ExecuteAsync("UPDATE dbo.ShopCouponClaimRule SET ProductIds='{}',CategoryIds=ARRAY[@category]", new { category });
        Assert.AreEqual(2m, (await Read<PosCouponInfo>(HttpMethod.Post,pos+"/coupons/quote",Owner,
            new PosCouponQuote(grant.Code,identity.MemberCode,[new(product,2)]))).Discount);
        await db.ExecuteAsync("UPDATE dbo.ShopCouponClaimRule SET ProductIds=ARRAY[@product],CategoryIds='{}'", new { product });
        Assert.AreEqual(2m, (await Read<PosCouponInfo>(HttpMethod.Post,pos+"/coupons/quote",Owner,
            new PosCouponQuote(grant.Code,identity.MemberCode,[new(product,2)]))).Discount);

        var one = Sale();
        var two = Sale();
        var results = await Task.WhenAll(SendAsync(client,HttpMethod.Post,pos+"/sales",Owner,one,one.SaleKey.ToString("N")),
            SendAsync(client,HttpMethod.Post,pos+"/sales",Owner,two,two.SaleKey.ToString("N")));
        PosReceipt receipt;
        try
        {
            Assert.HasCount(1, results.Where(response => response.StatusCode == HttpStatusCode.Conflict));
            receipt = (await results.Single(response => response.IsSuccessStatusCode).Content.ReadFromJsonAsync<PosReceipt>(Ct))!;
        }
        finally { foreach(var response in results) response.Dispose(); }
        Assert.AreEqual(grant.Code, receipt.CouponCode);
        Assert.AreEqual(18m, receipt.Amount);
        Assert.IsEmpty(await Read<StoreCouponGrant[]>(HttpMethod.Get, root + "/commerce/coupons", customer, null));
        var historyPath = root + "/commerce/coupons/history";
        var used = (await Read<CouponHistoryGrant[]>(HttpMethod.Get,historyPath,customer,null)).Single();
        Assert.AreEqual("used",used.Status); Assert.HasCount(1,used.History);
        Assert.AreEqual(2m,used.History[0].Discount); Assert.IsFalse(string.IsNullOrWhiteSpace(used.History[0].OrderNumber));
        Assert.IsNull(used.History[0].RestoredOnUtc);
        Assert.IsEmpty(await Read<CouponHistoryGrant[]>(HttpMethod.Get,historyPath,Guid.NewGuid(),null));
        Assert.IsEmpty(await Read<CouponHistoryGrant[]>(HttpMethod.Get,"/api/hosted-shops/2/commerce/coupons/history",customer,null));

        var line = receipt.Lines.Single().DeliveryItemId;
        await Read<PosRefundResult>(HttpMethod.Post,pos+$"/sales/{receipt.OrderId}/returns",Owner,
            new PosRefundInput(shift.Id,[new(line,1)],"部分退"),"partial");
        Assert.IsEmpty(await Read<StoreCouponGrant[]>(HttpMethod.Get, root + "/commerce/coupons", customer, null));
        var final = new PosRefundInput(shift.Id,[new(line,1)],"整单退");
        await Read<PosRefundResult>(HttpMethod.Post,pos+$"/sales/{receipt.OrderId}/returns",Owner,final,"final");
        await Read<PosRefundResult>(HttpMethod.Post,pos+$"/sales/{receipt.OrderId}/returns",Owner,final,"final");
        Assert.HasCount(1, await Read<StoreCouponGrant[]>(HttpMethod.Get, root + "/commerce/coupons", customer, null));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopCouponGrantUse WHERE RestoredOnUtc IS NOT NULL"));
        var restored = (await Read<CouponHistoryGrant[]>(HttpMethod.Get,historyPath,customer,null)).Single();
        Assert.AreEqual("available",restored.Status); Assert.HasCount(1,restored.History);
        Assert.IsNotNull(restored.History[0].RestoredOnUtc);

        PosSaleInput Sale() => new(Guid.NewGuid(),shift.Id,[new(product,2)],new("Manual","Cash",18),identity.MemberCode,grant.Code,18);
        async Task<T> Read<T>(HttpMethod method,string path,Guid actor,object? body,string? key=null)
        {
            using var result=await SendAsync(client,method,path,actor,body,key);
            Assert.AreEqual(HttpStatusCode.OK,result.StatusCode,await result.Content.ReadAsStringAsync(Ct));
            return (await result.Content.ReadFromJsonAsync<T>(Ct))!;
        }
        async Task Reject(HttpMethod method,string path,Guid actor,object body,HttpStatusCode expected)
        {
            using var result=await SendAsync(client,method,path,actor,body);
            Assert.AreEqual(expected,result.StatusCode,await result.Content.ReadAsStringAsync(Ct));
        }
    });
}
