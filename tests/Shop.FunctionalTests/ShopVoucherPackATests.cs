using System.Globalization;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task PackAVoucherListFiltersAndRejectsInvalidParameters() => WithApiAsync(async (db, client, _) =>
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        async Task<ShopVoucherDetail> Draft(string memo, string code, decimal amount) =>
            await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath,
                new ShopVoucherDraft(Guid.NewGuid(), date, [new(code, amount, 0), new("3101", 0, amount)], memo));
        var first = await Draft("Pack A 核对", "1001", 10.1234m);
        await Draft("Pack A 核对", "1001", 20m);
        await Draft("其他摘要", "1002", 10.1234m);
        var posted = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post,
            $"{VoucherPath}/{first.Header.VoucherKey}/post", key: Guid.NewGuid().ToString("N"));

        Task<ShopVoucherPage> List(string query) => ReadAsync<ShopVoucherPage>(client, HttpMethod.Get, VoucherPath + "?" + query);
        Assert.AreEqual(2L, (await List("keyword=%20Pack%20A%20")).Total);
        Assert.AreEqual(first.Header.VoucherKey, (await List("keyword=" + posted.Header.VoucherNumber)).Items.Single().VoucherKey);
        Assert.AreEqual(2L, (await List("accountCode=1001")).Total);
        Assert.AreEqual(2L, (await List("minAmount=10.1234&maxAmount=10.1234")).Total);
        Assert.AreEqual(1L, (await List("minAmount=11&maxAmount=20")).Total);
        var iso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var query = $"from={iso}&to={iso}&sourceType=Manual&status=1&keyword=Pack&accountCode=1001&minAmount=10&maxAmount=11&pageSize=1";
        Assert.AreEqual(first.Header.VoucherKey, (await List(query)).Items.Single().VoucherKey);
        var next = await List(query + "&pageIndex=1");
        Assert.AreEqual(1L, next.Total);
        Assert.IsEmpty(next.Items);
        Assert.AreEqual(0L, (await List("keyword=" + Uri.EscapeDataString("' OR 1=1 -- %_"))).Total);
        foreach (var invalid in new[] { "minAmount=10&maxAmount=9", "minAmount=-1", "maxAmount=1.00000",
            "maxAmount=100000000000001", "minAmount=abc", "from=2026-12-01&to=2026-11-01",
            "from=bad", "status=bad", "status=3", "pageSize=0", "keyword=" + new string('x', 101),
            "accountCode=" + new string('1', 21) })
            await ErrorAsync(client, HttpMethod.Get, VoucherPath + "?" + invalid, 400, "validation_error");
        Assert.AreEqual(3L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.Voucher"));
    });

    [TestMethod]
    public Task PackAPostingRequestsCommitIndependentlyAndReplayWithoutNewNumbers() => WithApiAsync(async (db, client, _) =>
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        async Task<Guid> Draft() => (await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath,
            new ShopVoucherDraft(Guid.NewGuid(), date, [new("1001", 10, 0), new("3101", 0, 10)]))).Header.VoucherKey;
        var first = $"{VoucherPath}/{await Draft()}/post";
        var second = $"{VoucherPath}/{await Draft()}/post";
        var retryKey = Guid.NewGuid().ToString("N");
        var posted = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, first, key: retryKey);
        await ErrorAsync(client, HttpMethod.Post, first, 409, "invalid_state", key: Guid.NewGuid().ToString("N"));
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, second, key: Guid.NewGuid().ToString("N"));
        Assert.AreEqual(posted.Header, (await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, first, key: retryKey)).Header);
        Assert.AreEqual(2L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.Voucher WHERE Status=1"));
    });
}
