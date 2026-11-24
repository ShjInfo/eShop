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
    private static readonly byte[] QrPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=");

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task MerchantQrIsOwnerManagedAndScopedToActiveBank(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var host = hosted ? await OpenHostedAsync(fixture) : null;
        using var local = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? host!.GetTestClient() : local!.CreateClient();
        var path = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop/pos/payment-qrs";
        var cashier = Guid.NewGuid();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier')", new { cashier });
        var bank = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES(gen_random_uuid(),'Test bank',1) RETURNING Id");
        var wallet = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=2");
        var input = new PosQrWrite(Guid.NewGuid(), "Test QR", "Bank", "Fixture merchant", "1234", bank, QrPng, "image/png", true);
        await ExpectAsync(client, HttpMethod.Post, path, cashier, HttpStatusCode.Forbidden, input);
        await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.BadRequest, input with { FundAccountId = wallet });
        await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.BadRequest, input with { Mime = "image/svg+xml" });
        await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.BadRequest, input with { Image = new byte[262145] });
        await ExpectAsync(client, HttpMethod.Post, path, Owner, HttpStatusCode.BadRequest, input with { Image = [] });
        var first = await Save(input);
        Assert.AreEqual(first, await Save(input));
        var second = await Save(input with { QrKey = Guid.NewGuid(), Name = "Second" });
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopPaymentQr WHERE IsDefault"));
        await ExpectAsync(client, HttpMethod.Put, path + "/" + first.Id, Owner, HttpStatusCode.Conflict, input with { RowVersion = first.RowVersion });
        using var picture = await SendAsync(client, HttpMethod.Get, path + $"/{second.Id}/image", cashier);
        Assert.AreEqual(HttpStatusCode.OK, picture.StatusCode);
        Assert.IsTrue(picture.Headers.CacheControl?.NoStore);
        CollectionAssert.AreEqual(QrPng, await picture.Content.ReadAsByteArrayAsync(Ct));
        await ExpectAsync(client, HttpMethod.Get, path + $"/{second.Id}/image", Viewer, HttpStatusCode.Forbidden);
        await ExpectAsync(client, HttpMethod.Post, path + $"/{second.Id}/active", Owner, HttpStatusCode.OK, new PosQrState(second.RowVersion, false));
        await ExpectAsync(client, HttpMethod.Get, path + $"/{second.Id}/image", cashier, HttpStatusCode.NotFound);
        using var usable = await SendAsync(client, HttpMethod.Get, path + "?usable=true", Owner);
        Assert.AreEqual(HttpStatusCode.OK, usable.StatusCode);
        CollectionAssert.AreEqual(new[] { first.Id }, (await usable.Content.ReadFromJsonAsync<PosQr[]>(Ct))!.Select(row => row.Id).ToArray());
        if (hosted)
            await ExpectAsync(client, HttpMethod.Get, $"/api/hosted-shops/2/api/shop/pos/payment-qrs/{second.Id}/image", Owner, HttpStatusCode.Forbidden);

        async Task<PosQr> Save(PosQrWrite value)
        {
            using var response = await SendAsync(client, HttpMethod.Post, path, Owner, value);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<PosQr>(Ct))!;
        }
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task MerchantQrPostsBankAndReconcilesShift(bool hosted) => WithShopsAsync(async fixture =>
    {
        await using var host = hosted ? await OpenHostedAsync(fixture) : null;
        using var local = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? host!.GetTestClient() : local!.CreateClient();
        var path = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop/pos";
        var cashier = Guid.NewGuid();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('QR fixture',10,true) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier');
            INSERT INTO shop.staff_permission(shop_id,user_id,permission,granted_by)
            SELECT GlobalShopId,@cashier,permission,@cashier FROM dbo.ShopInstance CROSS JOIN unnest(ARRAY['pos.refund','pos.close']) permission;
            INSERT INTO dbo.AccountingPeriod(Year,Month)
            VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int)
            ON CONFLICT DO NOTHING;
            SELECT * FROM dbo.inventory_post(@product,@warehouse,5,3,'Initial',gen_random_uuid(),NULL,'qr-fixture',NULL,NULL);
            """, new { cashier, product, warehouse });
        var bank = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES(gen_random_uuid(),'Fixture bank',1) RETURNING Id");
        var wallet = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=2");
        var qr = await Post<PosQr>("/payment-qrs", Owner,
            new PosQrWrite(Guid.NewGuid(), "Fixture QR", "Bank", "Fixture merchant", "1234", bank, QrPng, "image/png", true), null);
        var terminal = await Post<PosTerminal>("/terminals", Owner, new PosTerminalInput(Guid.NewGuid(), "Fixture POS", warehouse), "terminal");
        var shift = await Post<PosShift>("/shifts", cashier, new PosOpenShift(Guid.NewGuid(), terminal.Id, 0m), "shift");
        var shiftPath = $"/shifts/{shift.Id}";
        var sale = new PosSaleInput(Guid.NewGuid(), shift.Id, [new(product, 2m)],
            new PosTenderInput("Manual", "AggregateQr", 20m, bank, "  FIXTURE-QR  ", qr.Id));
        foreach (var reference in new string?[] { null, " ", new string('A', 81) })
            await Reject("/sales", sale with { Tender = sale.Tender with { Reference = reference } }, HttpStatusCode.BadRequest);
        await Reject("/sales", sale with { Tender = sale.Tender with { Received = 19m } }, HttpStatusCode.Conflict);
        await Reject("/sales", sale with { Tender = sale.Tender with { FundAccountId = wallet } }, HttpStatusCode.NotFound);
        var receipt = await Post<PosReceipt>("/sales", cashier, sale, "sale");
        Assert.AreEqual("FIXTURE-QR", receipt.Reference);
        Assert.AreEqual(receipt.OrderId, (await Post<PosReceipt>("/sales", cashier, sale, "sale")).OrderId);
        var duplicate = await Post<PosReceipt>("/sales", cashier, sale with { SaleKey = Guid.NewGuid() }, "another-sale");
        Assert.IsTrue(duplicate.ReferenceRepeated);
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPaymentTender WHERE ConfirmedBy=@cashier AND Reference='FIXTURE-QR'", new { cashier }));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction WHERE SourceType='PosSale' AND FundAccountId=@bank", new { bank }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction WHERE SourceType='PosSale' AND FundAccountId=@wallet", new { wallet }));
        Assert.AreEqual(40m, await db.ExecuteScalarAsync<decimal>("""
            SELECT sum(e.Debit) FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId
            JOIN dbo.Voucher v ON v.Id=e.VoucherId WHERE v.SourceType='SalesDelivery' AND a.AccountCode='1002'
            """));
        var refund = new PosRefundInput(shift.Id, [new(receipt.Lines[0].DeliveryItemId, 1m)], "fixture");
        var refundPath = $"/sales/{receipt.OrderId}/returns";
        await Reject(refundPath, refund, HttpStatusCode.BadRequest);
        Assert.AreEqual(10m, (await Post<PosRefundResult>(refundPath, cashier, refund with { Reference = "RETURN-QR" }, "refund")).Amount);
        Assert.AreEqual(bank, await db.ExecuteScalarAsync<long>("""
            SELECT f.FundAccountId FROM dbo.PosRefund r JOIN dbo.FundTransaction f ON f.Id=r.FundTransactionId
            WHERE r.Reference='RETURN-QR'
            """));
        using var xResponse = await SendAsync(client, HttpMethod.Get, path + shiftPath + "/summary", Viewer);
        Assert.AreEqual(HttpStatusCode.OK, xResponse.StatusCode);
        var x = (await xResponse.Content.ReadFromJsonAsync<PosShiftSummary>(Ct))!;
        Assert.AreEqual(40m, x.ManualQrSales);
        Assert.AreEqual(10m, x.ManualQrRefunds);
        Assert.AreEqual(30m, x.ExpectedQr);
        await Reject(shiftPath + "/close", new PosCloseShift(0m), HttpStatusCode.BadRequest);
        await Reject(shiftPath + "/close", new PosCloseShift(0m, 29m, CountedCard: 0m), HttpStatusCode.BadRequest);
        await Post<PosShift>(shiftPath + "/close", cashier, new PosCloseShift(0m, 29m, "fixture difference", 0m,x.Revision), "close");
        using var zResponse = await SendAsync(client, HttpMethod.Get, path + shiftPath + "/summary", Viewer);
        Assert.AreEqual(HttpStatusCode.OK, zResponse.StatusCode);
        var z = (await zResponse.Content.ReadFromJsonAsync<PosShiftSummary>(Ct))!;
        Assert.AreEqual(-1m, z.CloseSnapshot!.Qr.Difference);
        Assert.AreEqual("fixture difference", z.CloseSnapshot.Reason);
        await Reject(shiftPath + "/qr-reconcile", new PosQrReconcile(null, null), HttpStatusCode.Conflict);
        var adjustment = new PosQrReconcile(30m, "fixture checked");
        await ExpectAsync(client, HttpMethod.Post, path + shiftPath + "/qr-reconcile", Viewer, HttpStatusCode.Forbidden, adjustment, "denied");
        await Reject(shiftPath + "/qr-reconcile", adjustment, HttpStatusCode.Conflict);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosShiftQrCheck WHERE ShiftId=@Id", new { shift.Id }));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosShift' AND EntityId=@ShiftKey
            AND Action='Close' AND OperatorId=@cashier
            """, new { shift.ShiftKey, cashier }));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosSale' AND Action='Refund'
            AND AfterJson->>'reference'='RETURN-QR' AND OperatorId=@cashier
            """, new { cashier }));

        async Task<T> Post<T>(string route, Guid actor, object body, string? key)
        {
            using var response = await SendAsync(client, HttpMethod.Post, path + route, actor, body, key);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }

        Task Reject(string route, object body, HttpStatusCode status) =>
            ExpectAsync(client, HttpMethod.Post, path + route, cashier, status, body, Guid.NewGuid().ToString("N"));
    });
}
