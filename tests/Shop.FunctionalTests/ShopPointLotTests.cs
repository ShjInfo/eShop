using Dapper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task OnlinePointsSpendEarliestLotAndRejectDoubleSpend() => WithShopsAsync(async fixture =>
    {
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var account = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.MemberPointAccount(MemberCode,PersonId) VALUES('F6-TEST',gen_random_uuid()) RETURNING Id");
        var order = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount)
            VALUES (gen_random_uuid(),gen_random_uuid(),'F6-POINTS','CNY',10,10) RETURNING Id
            """);
        var first = Guid.NewGuid();
        Assert.IsTrue(await Post(40, 0, first));
        Assert.IsTrue(await Post(60, 0, Guid.NewGuid()));
        await db.ExecuteAsync("UPDATE dbo.MemberPointLot SET ExpiresOnUtc=now()+interval '1 day' WHERE EventKey=@first", new { first });
        var results = await Task.WhenAll(Post(0, 60, Guid.NewGuid()), Post(0, 60, Guid.NewGuid()));
        Assert.HasCount(1, results.Where(result => result));
        Assert.AreEqual(0L, await db.ExecuteScalarAsync<long>("SELECT Remaining FROM dbo.MemberPointLot WHERE EventKey=@first", new { first }));
        Assert.AreEqual(40L, await Balance());
        await db.ExecuteAsync("UPDATE dbo.MemberPointLot SET ExpiresOnUtc=now()-interval '1 second' WHERE Remaining>0 AND AccountId=@account", new { account });
        Assert.AreEqual(0L, await Balance());
        Assert.IsTrue(await Post(-40, 0, Guid.NewGuid()));
        Assert.AreEqual(-40L, await Balance());
        Assert.IsTrue(await Post(25, 0, Guid.NewGuid()));
        Assert.AreEqual(-15L, await Balance());
        Assert.IsTrue(await Post(20, 0, Guid.NewGuid()));
        Assert.AreEqual(5L, await Balance());

        async Task<bool> Post(long earned, long redeemed, Guid key)
        {
            await using var connection = new NpgsqlConnection(fixture.FirstShop);
            return await connection.ExecuteScalarAsync<bool>("SELECT dbo.member_point_post(@account,@order,@key,@earned,@redeemed)",
                new { account, order, key, earned, redeemed });
        }
        Task<long> Balance() => db.ExecuteScalarAsync<long>("SELECT dbo.member_point_available(@account)", new { account });
    });
}
