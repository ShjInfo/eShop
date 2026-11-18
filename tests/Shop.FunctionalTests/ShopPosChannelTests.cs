using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow("local")]
    [DataRow("platform")]
    public Task ChannelEvidenceSurvivesPostingFailureAndRefundsOnlyOnce(string mode) => WithShopsAsync(async fixture =>
    {
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var shopKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopInstanceKey FROM dbo.ShopInstance");
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>(
            "INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('Channel test',10,true) RETURNING Id");
        var terminal = await ShopPos.RegisterAsync(db, Owner, mode, "terminal", new(Guid.NewGuid(), "Test", warehouse), Ct);
        var shift = await ShopPos.OpenAsync(db, Owner, mode, "shift", new(Guid.NewGuid(), terminal.Id, 0), Ct);
        var sale = new PosSaleInput(Guid.NewGuid(), shift.Id, [new(product, 2)], new("Test", "AggregateQr", 20));
        var checkout = new PosChannelCheckout(shopKey, "test-channel", "test-merchant", "sale-1", "CNY", 20, sale);
        Assert.AreEqual("Pending", await ShopPos.BeginChannelPaymentAsync(db, Owner, true, mode, checkout, Ct));
        Assert.AreEqual("Pending", await ShopPos.BeginChannelPaymentAsync(db, Owner, true, mode, checkout, Ct));
        await Error("duplicate_request", () => ShopPos.BeginChannelPaymentAsync(db, Owner, true, mode, checkout with { ChannelOrder = "changed" }, Ct));
        await Error("pos_channel_not_confirmed", () => ShopPos.PostChannelPaymentAsync(db, sale.SaleKey, Ct));
        await Error("pos_channel_not_confirmed", () => ShopPos.SellAsync(db, Owner, true, mode, "manual",
            sale with { Tender = sale.Tender with { Provider = "Manual" } }, false, _ => Task.FromResult(true), Ct));

        var evidence = new PosChannelEvidence(shopKey, checkout.Channel, checkout.Merchant, checkout.ChannelOrder,
            "success", "CNY", 20, "Succeeded");
        await Error("pos_channel_signature_invalid", () => Accept(evidence, "bad"));
        await Error("pos_channel_order_unknown", () => Accept(evidence with { ChannelOrder = "unknown" }));
        await Error("pos_channel_scope_mismatch", () => Accept(evidence with { ShopKey = Guid.NewGuid() }));
        await Error("pos_channel_scope_mismatch", () => Accept(evidence with { Currency = "USD" }));
        await Error("pos_channel_amount_mismatch", () => Accept(evidence with { Amount = 19 }));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPaymentEvent"));
        Assert.AreEqual("Failed", await Accept(evidence with { EventId = "failed", Outcome = "Failed" }));
        Assert.AreEqual("Confirmed", await Accept(evidence));
        await using (var reopened = new NpgsqlConnection(fixture.FirstShop))
        {
            await reopened.OpenAsync(Ct);
            Assert.AreEqual(new PosChannelStatus("Confirmed", null), await ShopPos.ChannelPaymentStatusAsync(reopened, sale.SaleKey, Ct));
            Assert.AreEqual("Confirmed", await ShopPos.AcceptChannelEvidenceAsync(reopened, new TestVerifier(),
                JsonSerializer.SerializeToUtf8Bytes(evidence), "fixture-proof", Ct));
        }
        Assert.AreEqual("Confirmed", await Accept(evidence with { EventId = "late-pending", Outcome = "Pending" }));
        Assert.AreEqual("Confirmed", await Accept(evidence));
        await Error("duplicate_request", () => Accept(evidence with { Outcome = "Failed" }));

        var error = await Assert.ThrowsExactlyAsync<PostgresException>(() => ShopPos.PostChannelPaymentAsync(db, sale.SaleKey, Ct));
        Assert.AreEqual("insufficient_stock", error.MessageText);
        Assert.AreEqual("Confirmed", await db.ExecuteScalarAsync<string>("SELECT State FROM dbo.PosPaymentAttempt"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountingPeriod(Year,Month)
            SELECT extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int
            ON CONFLICT DO NOTHING;
            SELECT * FROM dbo.inventory_post(@product,@warehouse,5,3,'Initial',gen_random_uuid(),NULL,'p402a-stock',NULL,NULL)
            """, new { product, warehouse });
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=11 WHERE Id=@product", new { product });
        await Error("pos_checkout_changed", () => ShopPos.PostChannelPaymentAsync(db, sale.SaleKey, Ct));
        Assert.AreEqual(new PosChannelStatus("Confirmed", null), await ShopPos.ChannelPaymentStatusAsync(db, sale.SaleKey, Ct));
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=10 WHERE Id=@product", new { product });
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit ADD CONSTRAINT RejectChannelSale CHECK (EntityType<>'PosSale')");
        var lateFailure = await Assert.ThrowsExactlyAsync<PostgresException>(() => ShopPos.PostChannelPaymentAsync(db, sale.SaleKey, Ct));
        Assert.AreEqual(PostgresErrorCodes.CheckViolation, lateFailure.SqlState);
        Assert.AreEqual(new PosChannelStatus("Confirmed", null), await ShopPos.ChannelPaymentStatusAsync(db, sale.SaleKey, Ct));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(5m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }));
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit DROP CONSTRAINT RejectChannelSale");
        var posts = await Task.WhenAll(Post(), Post());
        var receipt = posts[0];
        Assert.AreEqual("External", receipt.Provider);
        Assert.AreEqual(receipt.OrderId, posts[1].OrderId);
        Assert.AreEqual(new PosChannelStatus("Posted", receipt.OrderId), await ShopPos.ChannelPaymentStatusAsync(db, sale.SaleKey, Ct));
        Assert.AreEqual("Posted", await Accept(evidence));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPayment"));

        var input = new PosRefundInput(shift.Id, [new(receipt.Lines.Single().DeliveryItemId, 1)], "Test");
        await Error("pos_refund_requires_channel", () => ShopPos.RefundAsync(db, Owner, true, mode, "manual-refund",
            receipt.OrderId, input, _ => Task.FromResult(true), Ct));
        var request = new PosChannelRefund(Guid.NewGuid(), sale.SaleKey, "refund-1", 10, input);
        await Error("pos_refund_exceeds_payment", () => ShopPos.BeginChannelRefundAsync(db, Owner, true, request with { Amount = 21 }, Ct));
        await Error("pos_channel_amount_mismatch", () => ShopPos.BeginChannelRefundAsync(db, Owner, true, request with { Amount = 9 }, Ct));
        Assert.AreEqual("Pending", await ShopPos.BeginChannelRefundAsync(db, Owner, true, request, Ct));
        Assert.AreEqual("Pending", await ShopPos.BeginChannelRefundAsync(db, Owner, true, request, Ct));
        var refundEvidence = evidence with { ChannelRefund = request.ChannelRefund, EventId = "refund-success", Amount = 10 };
        await Error("pos_channel_order_unknown", () => Accept(refundEvidence with { ChannelRefund = "unknown" }));
        Assert.AreEqual("Confirmed", await Accept(refundEvidence));
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit ADD CONSTRAINT RejectChannelRefund CHECK (EntityType<>'PosSale' OR Action<>'Refund')");
        await Assert.ThrowsExactlyAsync<PostgresException>(() => ShopPos.PostChannelRefundAsync(db, request.RefundKey, Ct));
        Assert.AreEqual(new PosChannelStatus("Confirmed", null), await ShopPos.ChannelRefundStatusAsync(db, request.RefundKey, Ct));
        Assert.AreEqual(0m, await db.ExecuteScalarAsync<decimal>("SELECT RefundedAmount FROM dbo.PosPayment"));
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        await db.ExecuteAsync("ALTER TABLE dbo.DocumentAudit DROP CONSTRAINT RejectChannelRefund");
        var refund = await ShopPos.PostChannelRefundAsync(db, request.RefundKey, Ct);
        Assert.AreEqual(10m, refund.Amount);
        Assert.AreEqual(refund.Return.Id, (await ShopPos.PostChannelRefundAsync(db, request.RefundKey, Ct)).Return.Id);
        Assert.AreEqual(new PosChannelStatus("Posted", refund.Return.Id), await ShopPos.ChannelRefundStatusAsync(db, request.RefundKey, Ct));
        Assert.AreEqual("Posted", await Accept(refundEvidence with { EventId = "refund-late-failed", Outcome = "Failed" }));
        await Error("pos_refund_exceeds_payment", () => ShopPos.BeginChannelRefundAsync(db, Owner, true,
            request with { RefundKey = Guid.NewGuid(), ChannelRefund = "refund-over", Amount = 11 }, Ct));
        Assert.AreEqual(4m, await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product", new { product }));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(2, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher WHERE TotalDebit=TotalCredit"));

        Task<string> Accept(PosChannelEvidence evt, string proof = "fixture-proof") =>
            ShopPos.AcceptChannelEvidenceAsync(db, new TestVerifier(), JsonSerializer.SerializeToUtf8Bytes(evt), proof, Ct);

        async Task<PosReceipt> Post()
        {
            await using var worker = new NpgsqlConnection(fixture.FirstShop);
            await worker.OpenAsync(Ct);
            return await ShopPos.PostChannelPaymentAsync(worker, sale.SaleKey, Ct);
        }

        static async Task Error(string type, Func<Task> action)
        {
            var exception = await Assert.ThrowsExactlyAsync<ShopOperationException>(action);
            Assert.AreEqual(type, exception.Type);
        }
    });

    private sealed class TestVerifier : IPosPaymentEventVerifier
    {
        public PosChannelEvidence? Verify(ReadOnlyMemory<byte> payload, string proof) =>
            proof == "fixture-proof" ? JsonSerializer.Deserialize<PosChannelEvidence>(payload.Span) : null;
    }
}
