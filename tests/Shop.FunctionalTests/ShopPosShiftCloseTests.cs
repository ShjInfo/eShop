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
    public Task PosDrawerHandoverAndBusinessDayAreFinal(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var host = hosted ? await OpenHostedAsync(fixture) : null;
        using var direct = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? host!.GetTestClient() : direct!.CreateClient();
        var path = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop/pos";
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var cashier = Guid.NewGuid();
        var next = Guid.NewGuid();
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('F2 fixture',10,true) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier'),(@next,'Cashier');
            INSERT INTO shop.staff_permission(shop_id,user_id,permission,granted_by)
                VALUES(1,@cashier,'pos.close',@owner),(1,@cashier,'pos.refund',@owner);
            INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES(gen_random_uuid(),'Test bank',1);
            INSERT INTO dbo.AccountingPeriod(Year,Month)
                VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int)
                ON CONFLICT DO NOTHING;
            SELECT dbo.inventory_post(@product,@warehouse,12,3,'Initial',gen_random_uuid(),NULL,'f2-fixture',NULL,NULL);
            """, new { cashier, next, owner = Owner, product, warehouse });
        var terminal = await Read<PosTerminal>(HttpMethod.Post, "/terminals", Owner,
            new PosTerminalInput(Guid.NewGuid(), "F2 fixture", warehouse), "terminal");
        var calendar = await Read<PosDayCut>(HttpMethod.Get, "/day-cut", Owner);
        Assert.AreEqual(TimeOnly.MinValue, calendar.Cutover);
        var localNow = await db.ExecuteScalarAsync<string>("SELECT to_char(clock_timestamp() AT TIME ZONE 'Asia/Shanghai','HH24:MI:SS')");
        var cut = TimeOnly.Parse(localNow!, System.Globalization.CultureInfo.InvariantCulture).AddHours(12);
        if (cut > new TimeOnly(23, 59, 55)) cut = new TimeOnly(23, 59, 55);
        var changed = await Read<PosDayCut>(HttpMethod.Put, "/day-cut", Owner, new PosDayCutChange(cut), "day-cut");
        Assert.AreEqual(cut, changed.Cutover);
        var date = changed.BusinessDay;
        var dayPath = $"/days/{date:yyyy-MM-dd}";
        var shift = await Read<PosShift>(HttpMethod.Post, "/shifts", cashier,
            new PosOpenShift(Guid.NewGuid(), terminal.Id, 50m), "open");
        var shiftPath = $"/shifts/{shift.Id}";
        await Reject(HttpMethod.Post, "/shifts", cashier, HttpStatusCode.Conflict,
            new PosOpenShift(Guid.NewGuid(), terminal.Id, 50m), "duplicate-open");
        await Reject(HttpMethod.Post, dayPath, cashier, HttpStatusCode.Conflict, key: "open-day");
        await Reject(HttpMethod.Post, shiftPath + "/close", next, HttpStatusCode.Forbidden, new { }, "unauthorized-close");
        await Reject(HttpMethod.Post, shiftPath + "/handover", next, HttpStatusCode.Forbidden, new { }, "unauthorized-handover");
        await Reject(HttpMethod.Get, dayPath, next, HttpStatusCode.Forbidden);
        await Reject(HttpMethod.Post, dayPath, next, HttpStatusCode.Forbidden, key: "unauthorized-day");
        await Reject(HttpMethod.Get, dayPath + "/csv", Viewer, HttpStatusCode.Forbidden);

        var sale = await Sell("Cash", "Manual", 2, 25m, "cash");
        var refundPath = $"/sales/{sale.OrderId}/returns";
        await Read<PosRefundResult>(HttpMethod.Post, refundPath, cashier,
            new PosRefundInput(shift.Id, [new(sale.Lines[0].DeliveryItemId, 1m)], "F2 fixture"), "partial-return");
        if (hosted)
        {
            await Sell("BankCard", "Sandbox", 1, 10m, "bank");
            await Sell("AggregateQr", "Sandbox", 1, 10m, "qr");
        }
        var electronic = hosted ? 10m : 0m;
        var reviewed=await Read<PosShiftSummary>(HttpMethod.Get,shiftPath+"/summary",cashier);
        var close = new PosCloseShift(59m, electronic, null, electronic,reviewed.Revision);
        await Reject(HttpMethod.Post, shiftPath + "/close", cashier, HttpStatusCode.BadRequest, close, "no-difference-reason");
        var handover = new PosShiftHandover(Guid.NewGuid(), close with { Note = "差一元" }, 55m, null, next);
        await Reject(HttpMethod.Post, shiftPath + "/handover", cashier, HttpStatusCode.BadRequest, handover, "no-opening-reason");
        await Reject(HttpMethod.Post, shiftPath + "/handover", cashier, HttpStatusCode.Conflict,
            handover with { OpeningCash = null, NextShiftKey = shift.ShiftKey }, "rollback");
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosShiftCloseSnapshot"));
        var handoverInput = hosted ? handover with { OpeningReason = "交还备用金四元" } : handover with { OpeningCash = null };
        var pair = await Read<PosShiftHandoverResult>(HttpMethod.Post, shiftPath + "/handover", cashier, handoverInput, "handover");
        Assert.AreEqual(pair, await Read<PosShiftHandoverResult>(HttpMethod.Post, shiftPath + "/handover", cashier, handoverInput, "handover"));
        Assert.AreEqual(60m, pair.Closed.Cash.Expected);
        Assert.AreEqual(-1m, pair.Closed.Cash.Difference);
        CollectionAssert.AreEqual(new[] { electronic, electronic }, new[] { pair.Closed.Card.Expected, pair.Closed.Qr.Expected });
        Assert.AreEqual(hosted ? 55m : 59m, pair.Opened.OpeningCash);
        Assert.AreEqual(next, pair.Opened.OpenedBy);
        Assert.AreEqual(date, pair.Closed.BusinessDay);
        await Reject(HttpMethod.Post, shiftPath + "/close", cashier, HttpStatusCode.Conflict, close with { Note = "already closed" }, "edit-shift");

        // The remaining refund is attributed to the shift which actually processed it.
        await Read<PosRefundResult>(HttpMethod.Post, refundPath, Owner,
            new PosRefundInput(pair.Opened.Id, [new(sale.Lines[0].DeliveryItemId, 1m)], "F2 second shift"), "second-return");
        var nextPath = $"/shifts/{pair.Opened.Id}";
        var nextReviewed=await Read<PosShiftSummary>(HttpMethod.Get,nextPath+"/summary",Owner);
        await Read<PosShift>(HttpMethod.Post, nextPath + "/close", Owner, new PosCloseShift(pair.Opened.OpeningCash - 10m, 0m, null, 0m,nextReviewed.Revision), "close-new");
        var saved = await Read<PosDaySnapshot>(HttpMethod.Post, dayPath, cashier, key: "day-close");
        var again = await Read<PosDaySnapshot>(HttpMethod.Get, dayPath, Owner);
        Assert.AreEqual(saved.ClosedOnUtc, again.ClosedOnUtc);
        CollectionAssert.AreEqual(saved.Tenders, again.Tenders);
        Assert.AreEqual(2L, saved.Shifts);
        Assert.AreEqual(hosted ? 3L : 1L, saved.Tenders.Sum(t => t.Orders));
        Assert.AreEqual(hosted ? 40m : 20m, saved.Tenders.Sum(t => t.Sales));
        Assert.AreEqual(20m, saved.Tenders.Sum(t => t.Refunds));
        Assert.AreEqual(-1m, saved.Tenders.Sum(t => t.Difference));
        Assert.AreEqual(2L, saved.Tenders.Single(t => t.Method == "Cash").Returns);
        using var csv = await SendAsync(client, HttpMethod.Get, path + dayPath + "/csv", cashier);
        Assert.AreEqual(HttpStatusCode.OK, csv.StatusCode, await csv.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.Contains(",Cash,1,20.0000,2,20.0000,0.0000,-1.0000", await csv.Content.ReadAsStringAsync(Ct));
        await Reject(HttpMethod.Post, "/shifts", cashier, HttpStatusCode.Conflict,
            new PosOpenShift(Guid.NewGuid(), terminal.Id, 50m), "after-day");
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosShift' AND Action='Close'"));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosShift' AND Action='Open'"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosDay' AND Action='Close'
                AND AfterJson->>'shopId'='1' AND jsonb_array_length(AfterJson->'snapshot'->'shifts')=2
                AND (AfterJson->'snapshot'->'shifts'->0->>'TerminalId')::bigint=@terminalId
                AND AfterJson->'snapshot'->'shifts'->0->>'Reason'='差一元'
            """, new { terminalId = terminal.Id }));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Denied' AND OperatorId=@next
                AND AfterJson->>'permission'='pos.close' AND AfterJson->>'endpoint' LIKE '%/shifts/%'
            """, new { next }));
        await Assert.ThrowsExactlyAsync<PostgresException>(() =>
            db.ExecuteAsync("UPDATE dbo.PosDayCloseSnapshot SET Snapshot='{}'"));
        await Assert.ThrowsExactlyAsync<PostgresException>(() =>
            db.ExecuteAsync("DELETE FROM dbo.PosShiftCloseSnapshot"));
        Assert.AreEqual(pair.Closed, (await Read<PosShiftSummary>(HttpMethod.Get, shiftPath + "/summary", cashier)).CloseSnapshot);

        Task<PosReceipt> Sell(string method, string provider, int quantity, decimal received, string key) =>
            Read<PosReceipt>(HttpMethod.Post, "/sales", cashier, new PosSaleInput(Guid.NewGuid(), shift.Id,
                [new(product, quantity)], new PosTenderInput(provider, method, received)), key);

        Task Reject(HttpMethod method, string route, Guid actor, HttpStatusCode status, object? body = null, string? key = null) =>
            ExpectAsync(client, method, path + route, actor, status, body, key);

        async Task<T> Read<T>(HttpMethod method, string route, Guid actor, object? body = null, string? key = null)
        {
            using var response = await SendAsync(client, method, path + route, actor, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });
}
