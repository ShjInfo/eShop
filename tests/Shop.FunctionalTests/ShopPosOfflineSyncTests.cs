using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PosQueueReplayAndTwoTerminalStockConflict(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var host = hosted ? await OpenHostedAsync(fixture) : null;
        using var direct = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? host!.GetTestClient() : direct!.CreateClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var (product, warehouse) = await SeedRealTimeProductAsync(db, 11);
        var pos = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop/pos";
        var scope = await Read<PosSaleScope>(HttpMethod.Get, "/session", null, null);
        var terminal1 = await Read<PosTerminal>(HttpMethod.Post, "/terminals", new PosTerminalInput(Guid.NewGuid(), "F5 A", warehouse), "terminal-a");
        var terminal2 = await Read<PosTerminal>(HttpMethod.Post, "/terminals", new PosTerminalInput(Guid.NewGuid(), "F5 B", warehouse), "terminal-b");
        using var duplicateTerminal = await SendAsync(client, HttpMethod.Post, pos + "/terminals", Owner,
            new PosTerminalInput(terminal1.TerminalKey, "Duplicate registration", warehouse), "duplicate-terminal");
        Assert.AreEqual(HttpStatusCode.Conflict, duplicateTerminal.StatusCode);
        var shift1 = await Read<PosShift>(HttpMethod.Post, "/shifts", new PosOpenShift(Guid.NewGuid(), terminal1.Id, 0), "shift-a");
        var shift2 = await Read<PosShift>(HttpMethod.Post, "/shifts", new PosOpenShift(Guid.NewGuid(), terminal2.Id, 0), "shift-b");
        Assert.AreNotEqual(shift1.Id, shift2.Id);
        Assert.AreEqual(terminal1.Id, shift1.TerminalId);
        Assert.AreEqual(terminal2.Id, shift2.TerminalId);

        var queued = Enumerable.Range(0, 10).Select(_ => Sale(terminal1, shift1)).ToArray();
        foreach (var sale in queued)
        {
            var receipt = await Read<PosReceipt>(HttpMethod.Post, "/sales", sale, sale.SaleKey.ToString("N"));
            var replay = await Read<PosReceipt>(HttpMethod.Post, "/sales", sale, sale.SaleKey.ToString("N"));
            Assert.AreEqual(receipt.OrderId, replay.OrderId);
        }
        Assert.AreEqual(10, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder WHERE PosShiftId=@Id", shift1));
        Assert.AreEqual(1m, (await StockAsync(db, product)).Available);

        var wrong = Sale(terminal2, shift1);
        using var mismatch = await SendAsync(client, HttpMethod.Post, pos + "/sales", Owner, wrong, wrong.SaleKey.ToString("N"));
        Assert.AreEqual(HttpStatusCode.Conflict, mismatch.StatusCode);
        using var mismatchBody = JsonDocument.Parse(await mismatch.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual("pos_terminal_mismatch", mismatchBody.RootElement.GetProperty("type").GetString());
        var wrongKey = Sale(terminal1, shift1);
        using var bad = await SendAsync(client, HttpMethod.Post, pos + "/sales", Owner, wrongKey, Guid.NewGuid().ToString("N"));
        Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);

        var a = Sale(terminal1, shift1);
        var b = Sale(terminal2, shift2);
        var outcomes = await Task.WhenAll(Post(a), Post(b));
        try
        {
            Assert.HasCount(1, outcomes.Where(response => response.StatusCode == HttpStatusCode.OK));
            var conflict = outcomes.Single(response => response.StatusCode == HttpStatusCode.Conflict);
            using var problem = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync(Ct));
            Assert.AreEqual("insufficient_stock", problem.RootElement.GetProperty("type").GetString());
        }
        finally { foreach (var response in outcomes) response.Dispose(); }
        Assert.AreEqual(0m, (await StockAsync(db, product)).Available);
        Assert.AreEqual(11, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder WHERE Channel='InStore'"));

        PosSaleInput Sale(PosTerminal terminal, PosShift shift) =>
            new(Guid.NewGuid(), shift.Id, [new(product, 1)], new("Manual", "Cash", 10), ExpectedAmount: 10, Scope: scope)
                { TerminalId = terminal.Id, TerminalKey = terminal.TerminalKey };
        Task<HttpResponseMessage> Post(PosSaleInput sale) =>
            SendAsync(client, HttpMethod.Post, pos + "/sales", Owner, sale, sale.SaleKey.ToString("N"));
        async Task<T> Read<T>(HttpMethod method, string path, object? body, string? key)
        {
            using var response = await SendAsync(client, method, pos + path, Owner, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });
}
