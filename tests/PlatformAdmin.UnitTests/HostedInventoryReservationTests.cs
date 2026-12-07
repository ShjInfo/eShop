using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass, DoNotParallelize]
public sealed class HostedInventoryReservationTests
{
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Ct => TestContext.CancellationToken;

    [TestMethod]
    public Task PlatformConsumptionUsesDatedConfirmedFactsAndExcludesUnpaidSimulatedAndForeignOrders() => WithShopAsync(true, async (_, db) =>
    {
        var person = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@person),(@stranger);
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,CustomerId,GlobalPersonId,OrderNumber,
                CurrencyCode,Subtotal,PayableAmount,CreatedOnUtc)
            SELECT gen_random_uuid(),gen_random_uuid(),c.Id,c.GlobalPersonId,v.Number,v.Currency,v.Amount,v.Amount,'2026-10-01T00:00:00Z'
            FROM (VALUES ('PARTIAL','CNY',20,@person),('FULL','CNY',10,@person),('USD','USD',8,@person),
                ('UNPAID','CNY',60,@person),('MOCK','CNY',70,@person),('UNKNOWN','CNY',80,@person),
                ('OTHER','CNY',90,@stranger)) AS v(Number,Currency,Amount,Person)
            JOIN dbo.Customer c ON c.GlobalPersonId=v.Person;
            INSERT INTO dbo.OnlineStockPayment(PaymentKey,ShopOrderId,PaidAmount,PaidOnUtc,Status,IsSimulated)
            SELECT gen_random_uuid(),Id,PayableAmount,'2026-11-30T15:59:59Z','Applied',
                CASE OrderNumber WHEN 'MOCK' THEN TRUE WHEN 'UNKNOWN' THEN NULL ELSE FALSE END
            FROM dbo.ShopOrder WHERE OrderNumber<>'UNPAID';
            UPDATE dbo.ShopOrder SET OrderStatus=4,ConfirmedPaidAmount=10,RefundedAmount=10 WHERE OrderNumber='FULL';
            INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES(gen_random_uuid(),'隔离平台钱包',2);
            WITH posted AS (
                INSERT INTO dbo.FundTransaction(TransactionKey,FundAccountId,Direction,Amount,SourceType,SourceId,
                    OccurredOnUtc,IdempotencyKey,CreatedBy,BalanceAfter)
                SELECT gen_random_uuid(),f.Id,2,v.Amount,'Refund',o.ShopOrderKey,'2026-11-30T16:00:00Z',v.Number,@person,0
                FROM (VALUES ('PARTIAL',7),('FULL',10),('MOCK',70)) v(Number,Amount)
                JOIN dbo.ShopOrder o ON o.OrderNumber=v.Number CROSS JOIN dbo.FundAccount f WHERE f.Name='隔离平台钱包'
                RETURNING Id,TransactionKey,SourceId,Amount,OccurredOnUtc
            )
            INSERT INTO dbo.ShopRefund(RefundKey,ShopOrderId,Amount,ReceivableAmount,PrepaidAmount,FundTransactionId,OccurredOnUtc)
            SELECT f.TransactionKey,o.Id,f.Amount,0,f.Amount,f.Id,f.OccurredOnUtc FROM posted f JOIN dbo.ShopOrder o ON o.ShopOrderKey=f.SourceId;
            INSERT INTO dbo.PosTerminal(TerminalKey,Name,Mode,WarehouseId,TaxRate,CreatedBy)
            SELECT gen_random_uuid(),'隔离 POS','platform',Id,0,@person FROM dbo.Warehouse WHERE IsDefault;
            INSERT INTO dbo.PosShift(ShiftKey,TerminalId,OpenedBy,OpeningCash,BusinessDay)
            SELECT gen_random_uuid(),Id,@person,0,'2026-12-01' FROM dbo.PosTerminal WHERE Name='隔离 POS';
            INSERT INTO dbo.ShopOrder(CustomerId,GlobalPersonId,OrderNumber,CurrencyCode,Subtotal,PayableAmount,
                Channel,PosTerminalId,PosShiftId,ReceiptNumber,OrderStatus,PaymentStatus,CreatedOnUtc)
            SELECT c.Id,@person,v.Number,'CNY',v.Amount,v.Amount,'InStore',t.Id,s.Id,v.Number,6,2,'2026-10-01T00:00:00Z'
            FROM (VALUES ('POS-REAL',11),('POS-SANDBOX',99)) v(Number,Amount)
            CROSS JOIN dbo.Customer c CROSS JOIN dbo.PosTerminal t JOIN dbo.PosShift s ON s.TerminalId=t.Id
            WHERE c.GlobalPersonId=@person AND t.Name='隔离 POS';
            WITH paid AS (
                INSERT INTO dbo.PosPayment(PaymentKey,ShopOrderId,Provider,Amount)
                SELECT gen_random_uuid(),Id,CASE OrderNumber WHEN 'POS-REAL' THEN 'Manual' ELSE 'Sandbox' END,PayableAmount
                FROM dbo.ShopOrder WHERE Channel='InStore' RETURNING Id,PaymentKey,Amount
            ), posted AS (
                INSERT INTO dbo.FundTransaction(TransactionKey,FundAccountId,Direction,Amount,SourceType,SourceId,
                    OccurredOnUtc,IdempotencyKey,CreatedBy,BalanceAfter)
                SELECT gen_random_uuid(),f.Id,1,p.Amount,'PosSale',p.PaymentKey,'2026-11-30T16:00:00Z',p.PaymentKey::text,@person,0
                FROM paid p CROSS JOIN dbo.FundAccount f WHERE f.Name='隔离平台钱包' RETURNING Id,SourceId
            )
            INSERT INTO dbo.PosPaymentTender(PaymentId,Method,Received,ChangeDue,FundTransactionId)
            SELECT p.Id,'Cash',p.Amount,0,f.Id FROM paid p JOIN posted f ON f.SourceId=p.PaymentKey;
            """, new { person, stranger });

        var november = await ShopPlatformConsumption.ReadAsync(db, person, new(2026, 11, 1), Ct);
        Assert.IsTrue(november.Incomplete);
        Assert.HasCount(3, november.Entries);
        Assert.IsTrue(november.Entries.All(entry => !entry.Refund && entry.Date == new DateOnly(2026, 11, 30)));
        Assert.AreEqual(30m, november.Entries.Where(entry => entry.Currency == "CNY").Sum(entry => entry.Amount));
        Assert.AreEqual(8m, november.Entries.Single(entry => entry.Currency == "USD").Amount);

        var december = await ShopPlatformConsumption.ReadAsync(db, person, new(2026, 12, 1), Ct);
        Assert.IsFalse(december.Incomplete);
        Assert.HasCount(3, december.Entries);
        Assert.IsTrue(december.Entries.All(entry => entry.Date == new DateOnly(2026, 12, 1)));
        Assert.AreEqual(2, december.Entries.Count(entry => entry.Refund));
        Assert.AreEqual(11m, december.Entries.Single(entry => !entry.Refund && entry.OrderNumber == "POS-REAL").Amount);
        Assert.AreEqual(7m, december.Entries.Single(entry => entry.OrderNumber == "PARTIAL").Amount);
        Assert.AreEqual(10m, december.Entries.Single(entry => entry.OrderNumber == "FULL").Amount);
        CollectionAssert.AreEqual(december.Entries, (await ShopPlatformConsumption.ReadAsync(db, person, new(2026, 12, 1), Ct)).Entries);
        Assert.IsEmpty((await ShopPlatformConsumption.ReadAsync(db, stranger, new(2026, 12, 1), Ct)).Entries);
    });

    [TestMethod]
    public Task FixedPricePaperOrdersKeepDeliveryAddressAndStorePickupSeparate() => WithShopAsync(true, async (_, db) =>
    {
        var service = new HostedShopCommerce(db.ConnectionString, cashierConfigured: true);
        var product = await ProductAsync(db, track: true);
        await db.ExecuteAsync("UPDATE dbo.Product SET Name='G01 抽纸一提', Price=9.90 WHERE Id=@product", new { product });
        await PostStockAsync(db, product, 2);

        var owner = await db.ExecuteScalarAsync<Guid>("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1");
        var denied = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => service.RotatePickupEntryAsync(Guid.NewGuid(), Ct));
        Assert.AreEqual(403, denied.StatusCode);
        var entry = await service.RotatePickupEntryAsync(owner, Ct);

        const string deliveryBuyer = "g01-delivery-buyer";
        var deliveryCart = await service.ChangeAsync(deliveryBuyer, new(product, 1, 0), Ct);
        var address = new StoreShippingAddress("隔离收件人", "1234567", "隔离收件地址");
        var delivery = await service.CheckoutAsync(deliveryBuyer, Guid.NewGuid(), Checkout(deliveryCart) with { Shipping = address }, Ct);
        Assert.AreEqual(9.90m, delivery.Total);
        Assert.AreEqual(address, JsonSerializer.Deserialize<StoreShippingAddress>(delivery.ShippingAddressJson));

        const string pickupBuyer = "g01-pickup-buyer";
        var pickupCart = await service.ChangeAsync(pickupBuyer, new(product, 1, 0), Ct);
        Assert.IsTrue(pickupCart.HasPaymentCashier);
        var pickup = await service.CheckoutAsync(pickupBuyer, Guid.NewGuid(), Checkout(pickupCart) with
        {
            Pickup = true,
            PickupEntryCode = entry.Code
        }, Ct);
        Assert.AreEqual(9.90m, pickup.Total);
        Assert.AreEqual("{}", pickup.ShippingAddressJson);
        Assert.AreEqual("pending", pickup.PickupStatus);
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.StorePickup"));
        Assert.AreEqual(0, delivery.PaymentStatus);
        Assert.AreEqual(0, pickup.PaymentStatus);
    });

    [TestMethod]
    public Task RepeatPurchaseChecksCurrentFactsAndMergesOnlyAfterExactConfirmation() => WithShopAsync(true, async (service, db) =>
    {
        const string buyer = "repeat-pilot-customer";
        var person = Guid.NewGuid();
        var valid = await ProductAsync(db, track: true);
        var soldOut = await ProductAsync(db, track: true);
        var unpublished = await ProductAsync(db, track: true);
        var changedVariant = await ProductAsync(db, track: true);
        var otherCart = await ProductAsync(db, track: true);
        foreach (var product in new[] { valid, soldOut, unpublished, changedVariant, otherCart })
            await PostStockAsync(db, product, 2);
        var option = new ShopVariantValue(Guid.NewGuid(), "规格", "小包", 0);
        Task SetVariant(ShopVariantValue value) => db.ExecuteAsync("""
            UPDATE dbo.Product SET VariantConfiguration=CAST(@json AS jsonb) WHERE Id=@changedVariant
            """, new { changedVariant, json = JsonSerializer.Serialize(new ShopVariantConfiguration([value], [])) });
        await SetVariant(option);
        var cart = await service.GetCartAsync(buyer, Ct);
        foreach (var product in new[] { valid, soldOut, unpublished, changedVariant })
        {
            cart = await service.ChangeAsync(buyer, new(product, product == soldOut ? 2 : 1, cart.Revision)
            { AttributeValueIds = product == changedVariant ? [option.Id] : [] }, Ct);
        }
        var first = await service.CheckoutAsync(buyer, person, Checkout(cart), Ct);
        await db.ExecuteAsync("""
            UPDATE dbo.ShopOrder SET OrderStatus=6,PaymentStatus=2,PaidOnUtc=clock_timestamp(),
                CompletedOnUtc=clock_timestamp(),ConfirmedPaidAmount=PayableAmount WHERE ShopOrderKey=@request;
            UPDATE dbo.HostedCheckoutRequest SET CouponCode='HISTORICAL' WHERE RequestId=@request;
            UPDATE dbo.Product SET Price=3 WHERE Id=@valid;
            UPDATE dbo.Product SET Published=false WHERE Id=@unpublished;
            """, new { request = first.RequestId, valid, unpublished });
        await SetVariant(option with { Value = "家庭包" });
        cart = await service.GetCartAsync(buyer, Ct);
        cart = await service.ChangeAsync(buyer, new(otherCart, 1, cart.Revision), Ct);
        var baseline = cart.Revision;

        var open = new ShopBusinessStatus(1, true, true, "营业中", DateTimeOffset.UtcNow, ShopBusinessHours.Default);
        var scope = new RepeatPurchaseScope(1, "隔离试点店", [valid, soldOut, unpublished, changedVariant], open, true);
        var quote = await service.RepeatPurchaseAsync(buyer, person, first.RequestId, scope, null, Ct);
        Assert.HasCount(4, quote.Lines);
        var eligible = quote.Lines.Single(line => line.Selectable);
        Assert.AreEqual(2m, eligible.PreviousPrice);
        Assert.AreEqual(3m, eligible.CurrentPrice);
        CollectionAssert.AreEquivalent(
            new[] { "商品或套餐共用库存不足，请调整数量。", "商品已下架或删除。", "现有规格与原单不同或商品名称已更新，请从商品页重新选择。" },
            quote.Lines.Where(line => !line.Selectable).Select(line => line.Problem).ToArray());
        Assert.HasCount(1, (await service.GetCartAsync(buyer, Ct)).Items);
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrder"));
        Assert.IsNotNull(quote.Confirmation);

        var denied = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            () => service.RepeatPurchaseAsync("foreign", Guid.NewGuid(), first.RequestId, scope, quote.Confirmation, Ct));
        Assert.AreEqual(404, denied.StatusCode);
        var closed = scope with { Business = open with { IsOpen = false, Message = ShopBusinessClock.RestMessage } };
        var staleHours = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            () => service.RepeatPurchaseAsync(buyer, person, first.RequestId, closed, quote.Confirmation, Ct));
        Assert.AreEqual(409, staleHours.StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=4 WHERE Id=@valid", new { valid });
        var stalePrice = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            () => service.RepeatPurchaseAsync(buyer, person, first.RequestId, scope, quote.Confirmation, Ct));
        Assert.AreEqual(409, stalePrice.StatusCode);
        Assert.AreEqual(baseline, (await service.GetCartAsync(buyer, Ct)).Revision);

        var beforeRestock = await service.RepeatPurchaseAsync(buyer, person, first.RequestId, closed, null, Ct);
        await PostStockAsync(db, valid, 2);
        var staleStock = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            () => service.RepeatPurchaseAsync(buyer, person, first.RequestId, closed, beforeRestock.Confirmation, Ct));
        Assert.AreEqual(409, staleStock.StatusCode);
        var withExisting = await service.ChangeAsync(buyer, new(valid, 1, baseline), Ct);
        var withExistingRevision = withExisting.Revision;
        var latest = await service.RepeatPurchaseAsync(buyer, person, first.RequestId, closed, null, Ct);
        Assert.AreEqual(4m, latest.Lines.Single(line => line.Selectable).CurrentPrice);
        await service.RepeatPurchaseAsync(buyer, person, first.RequestId, closed, latest.Confirmation!, Ct);
        var replay = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            () => service.RepeatPurchaseAsync(buyer, person, first.RequestId, closed, latest.Confirmation, Ct));
        Assert.AreEqual(409, replay.StatusCode);
        var merged = await service.GetCartAsync(buyer, Ct);
        Assert.AreEqual(withExistingRevision + 1, merged.Revision);
        Assert.IsNull(merged.CouponCode);
        CollectionAssert.AreEquivalent(new[] { valid, otherCart }, merged.Items.Select(line => line.ProductId).ToArray());
        Assert.AreEqual(2, merged.Items.Single(line => line.ProductId == valid).Quantity);
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrder"));
        var second = await service.CheckoutAsync(buyer, person, Checkout(merged), Ct);
        Assert.AreNotEqual(first.RequestId, second.RequestId);
        Assert.AreEqual(10m, second.Total);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PickupRescheduleKeepsOriginalUntilOwnerAndBuyerCompleteTheChange(bool food) => WithShopAsync(true, async (service, db) =>
    {
        const string buyer = "pickup-wk54-buyer";
        var actor = Guid.NewGuid();
        var merchant = await db.ExecuteScalarAsync<Guid>("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance");
        Guid[] members = [actor];
        var minutes = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute;
        var now = new DateTime(minutes * TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        var original = food ? now.AddHours(2) : now.AddMinutes(-10);
        var oldEnd = food ? original.AddHours(1) : now.AddHours(8);
        var newStart = now.AddDays(1);
        var newEnd = newStart.AddHours(1);
        var product = await ProductAsync(db, track: false);
        var draft = Guid.NewGuid();
        if (food)
            await db.ExecuteAsync("""
                INSERT INTO dbo.ShopListingDraft(DraftKey,TemplateCode,TemplateVersion,Title,FieldValues)
                VALUES(@draft,'G08',1,'试点餐饮','{}')
                """, new { draft });
        var hours = ShopBusinessHours.Default;
        var order = await Seed(original, oldEnd);

        var request = new PickupRescheduleProposal(Guid.NewGuid(), newStart, newEnd);
        Assert.IsNull(await service.ReadPickupScheduleAsync(order, buyer, Guid.NewGuid(), members, hours, now, Ct));
        Assert.IsNull(await service.ReadPickupScheduleAsync(order, buyer, actor, [], hours, now, Ct));
        var denied = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            service.ProposePickupRescheduleAsync(order, actor, members, request, hours, 1, now, Ct));
        Assert.AreEqual(404, denied.StatusCode);
        var closed = hours with { Enabled = true };
        var outsideHours = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            service.ProposePickupRescheduleAsync(order, merchant, members, request, closed, 1, now, Ct));
        Assert.AreEqual(409, outsideHours.StatusCode);

        var pending = await service.ProposePickupRescheduleAsync(order, merchant, members, request, hours, 1, now, Ct);
        Assert.AreEqual(original, pending.StartsAt);
        Assert.AreEqual(oldEnd, pending.EndsAt);
        Assert.IsNull(pending.Changes.Single().Accepted);
        Assert.AreEqual(request.ChangeKey, (await service.ProposePickupRescheduleAsync(order, merchant, members, request, hours, 1, now, Ct)).Changes.Single().ChangeKey);
        var twoPending = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            service.ProposePickupRescheduleAsync(order, merchant, members, request with { ChangeKey = Guid.NewGuid() }, hours, 1, now, Ct));
        Assert.AreEqual(409, twoPending.StatusCode);
        Assert.IsEmpty(await service.ReadTradeRemindersAsync("foreign", 1, now.AddDays(-1), Ct));
        Assert.AreEqual(1, (await service.ReadTradeRemindersAsync(buyer, 1, now.AddDays(-1), Ct))
            .Count(row => row.Kind == "pickup-reschedule-proposed" && row.EventKey == request.ChangeKey));
        var missingDecision = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            service.DecidePickupRescheduleAsync(order, buyer, actor, members, new(request.ChangeKey, null), hours, 1, now, Ct));
        Assert.AreEqual(400, missingDecision.StatusCode);

        if (food)
        {
            var competing = await Seed(newStart, newEnd);
            var capacity = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
                service.DecidePickupRescheduleAsync(order, buyer, actor, members, new(request.ChangeKey, true), hours, 1, now, Ct));
            Assert.AreEqual(409, capacity.StatusCode);
            Assert.AreEqual(original, (await service.ReadPickupScheduleAsync(order, buyer, actor, members, hours, now, Ct))!.StartsAt);
            await db.ExecuteAsync("UPDATE dbo.ShopOrder SET OrderStatus=4 WHERE ShopOrderKey=@competing", new { competing });
        }
        var accepted = await service.DecidePickupRescheduleAsync(order, buyer, actor, members, new(request.ChangeKey, true), hours, 1, now, Ct);
        Assert.AreEqual(newStart, accepted.StartsAt);
        Assert.AreEqual(newEnd, accepted.EndsAt);
        Assert.AreEqual(original, accepted.Changes.Single().PreviousStartsAt);
        Assert.AreEqual(oldEnd, accepted.Changes.Single().PreviousEndsAt);
        Assert.IsTrue(accepted.Changes.Single().Accepted);
        await service.DecidePickupRescheduleAsync(order, buyer, actor, members, new(request.ChangeKey, true), hours, 1, now, Ct);
        var reminders = await service.ReadTradeRemindersAsync(buyer, 1, now.AddDays(-1), Ct);
        var confirmed = reminders.Single(row => row.Kind == "pickup-reschedule-confirmed");
        Assert.AreEqual(request.ChangeKey, confirmed.EventKey);
        Assert.AreEqual(order, confirmed.RequestId);
        Assert.AreEqual(newStart, confirmed.StartsAtUtc);
        Assert.AreEqual(newEnd, confirmed.EndsAtUtc);
        Assert.AreEqual(2m, await db.ExecuteScalarAsync<decimal>("SELECT ConfirmedPaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@order", new { order }));
        Assert.AreEqual(newEnd, await db.ExecuteScalarAsync<DateTime>(food
            ? "SELECT a.PickupDueAt FROM dbo.OccasionOrder a JOIN dbo.ShopOrder o ON o.Id=a.OrderId WHERE o.ShopOrderKey=@order"
            : "SELECT p.ExpiresAt FROM dbo.StorePickup p JOIN dbo.ShopOrder o ON o.Id=p.OrderId WHERE o.ShopOrderKey=@order", new { order }));

        var next = new PickupRescheduleProposal(Guid.NewGuid(), newStart.AddDays(1), newEnd.AddDays(1));
        await service.ProposePickupRescheduleAsync(order, merchant, members, next, hours, 1, now, Ct);
        var declined = await service.DecidePickupRescheduleAsync(order, buyer, actor, members, new(next.ChangeKey, false), hours, 1, now, Ct);
        Assert.AreEqual(newStart, declined.StartsAt);
        Assert.IsFalse(declined.Changes.Single(row => row.ChangeKey == next.ChangeKey).Accepted);
        if (food)
        {
            var ready = new HotDishAction(Guid.NewGuid());
            var early = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
                service.RecordHotDishAsync(order, "ready", merchant, ready, original, Ct));
            Assert.AreEqual(409, early.StatusCode);
            Assert.AreEqual(ready.Key, (await service.RecordHotDishAsync(order, "ready", merchant, ready, newStart, Ct)).ReadyKey);
            Assert.IsNotNull((await service.RecordHotDishAsync(order, "pickup", actor, ready, newStart, Ct)).PickedUpAt);
        }
        TestContext.WriteLine($"PICKUP_RESCHEDULE {(food ? "G08" : "STORE")} {order:D} {request.ChangeKey:D} {original:O} {oldEnd:O} {newStart:O} {newEnd:O}");

        async Task<Guid> Seed(DateTime start, DateTime end)
        {
            var cart = await service.GetCartAsync(buyer, Ct);
            cart = await service.ChangeAsync(buyer, new(product, 1, cart.Revision), Ct);
            var result = await service.CheckoutAsync(buyer, actor, Checkout(cart), Ct);
            var key = result.RequestId;
            var line = Guid.NewGuid();
            await db.ExecuteAsync("""
                UPDATE dbo.ShopOrder SET OrderStatus=2,PaymentStatus=2,PaidOnUtc=@start,ConfirmedPaidAmount=PayableAmount
                WHERE ShopOrderKey=@key
                """, new { key, start });
            if (food)
                await db.ExecuteAsync("""
                    INSERT INTO dbo.OccasionQuote(QuoteKey,Category,Buyer,Title,Location,DueAt,PublishedBy,DraftKey,DraftRevision)
                    VALUES(@key,'G08',@actor,'试点餐饮','门店',@end,@merchant,@draft,1);
                    INSERT INTO dbo.OccasionQuoteLine(LineKey,QuoteKey,Kind,Terms,Worker,StartsAt,EndsAt,Units,UnitPrice)
                    VALUES(@line,@key,'HotDish','一份餐食',@merchant,@start,@end,1,2);
                    INSERT INTO dbo.OccasionOrder(OrderId,QuoteKey) SELECT ShopOrderId,@key FROM dbo.HostedCheckoutRequest WHERE RequestId=@key;
                    INSERT INTO dbo.OccasionHotDish(OrderId) SELECT ShopOrderId FROM dbo.HostedCheckoutRequest WHERE RequestId=@key;
                    INSERT INTO dbo.OccasionOrderLine(OrderItemId,OrderId,LineKey,CurrentWorker,CurrentTerms,StartsAt,EndsAt)
                    SELECT i.Id,r.ShopOrderId,@line,@merchant,'一份餐食',@start,@end
                    FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrderItem i ON i.ShopOrderId=r.ShopOrderId WHERE r.RequestId=@key;
                    """, new { key, actor, merchant, line, start, end, draft });
            else
                await db.ExecuteAsync("""
                    INSERT INTO dbo.StorePickup(OrderId,Token,ExpiresAt)
                    SELECT ShopOrderId,@token,@end FROM dbo.HostedCheckoutRequest WHERE RequestId=@key
                    """, new { key, token = Guid.NewGuid().ToString("N"), end });
            return key;
        }
    });

    [TestMethod]
    public Task TradeReminderProjectionUsesOwnedFactsAndOneRowPerRefundPhase() => WithShopAsync(true, async (service, db) =>
    {
        const string buyer = "trade-reminder-buyer";
        var actor = Guid.NewGuid();
        var item = await ProductAsync(db, track: false);
        async Task<StoreOrder> MakeOrder(string subject)
        {
            var previous = await service.GetCartAsync(subject, Ct);
            var cart = await service.ChangeAsync(subject, new(item, 1, previous.Revision), Ct);
            return await service.CheckoutAsync(subject, actor, Checkout(cart), Ct);
        }

        var dish = await MakeOrder(buyer);
        var visit = await MakeOrder(buyer);
        var refund = Guid.NewGuid();
        var ready = Guid.NewGuid();
        var change = Guid.NewGuid();
        var now = DateTime.UtcNow.AddMinutes(-3);
        var cutoff = now.AddDays(-30);
        await db.ExecuteAsync("""
            INSERT INTO dbo.OccasionQuote(QuoteKey,Category,Buyer,Title,Location,DueAt,PublishedBy)
            VALUES(@dish,'G08',@actor,'餐饮','门店',@now+interval '1 day',@actor),
                  (@visit,'S24',@actor,'预约','门店',@now+interval '2 days',@actor);
            INSERT INTO dbo.OccasionOrder(OrderId,QuoteKey)
                SELECT ShopOrderId,RequestId FROM dbo.HostedCheckoutRequest WHERE RequestId IN (@dish,@visit);
            INSERT INTO dbo.OccasionHotDish(OrderId,ReadyKey,ReadyAt)
                SELECT ShopOrderId,@ready,@now FROM dbo.HostedCheckoutRequest WHERE RequestId=@dish;
            INSERT INTO dbo.OccasionQuoteLine(LineKey,QuoteKey,Kind,Terms,Worker,StartsAt,EndsAt,Units,UnitPrice)
            VALUES(@change,@visit,'GardenVisit','一次服务',@actor,@now+interval '1 day',@now+interval '25 hours',1,2);
            INSERT INTO dbo.OccasionOrderLine(OrderItemId,OrderId,LineKey,CurrentWorker,CurrentTerms,StartsAt,EndsAt)
                SELECT i.Id,r.ShopOrderId,@change,@actor,'一次服务',@now+interval '1 day',@now+interval '25 hours'
                FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrderItem i ON i.ShopOrderId=r.ShopOrderId WHERE r.RequestId=@visit;
            INSERT INTO dbo.OccasionGardenReschedule(ChangeKey,OrderItemId,PreviousStartsAt,PreviousEndsAt,StartsAt,EndsAt,ProposedBy,ProposedAt)
                SELECT @change,OrderItemId,StartsAt,EndsAt,StartsAt+interval '2 hours',EndsAt+interval '2 hours',@actor,@now
                FROM dbo.OccasionOrderLine WHERE LineKey=@change;
            INSERT INTO dbo.OccasionRefund(OrderId,RefundKey,Amount,RequestedAt)
                SELECT ShopOrderId,@refund,1,@now FROM dbo.HostedCheckoutRequest WHERE RequestId=@dish;
            """, new { dish = dish.RequestId, visit = visit.RequestId, actor, ready, change, refund, now });

        var initial = await service.ReadTradeRemindersAsync(buyer, 1, cutoff, Ct);
        CollectionAssert.AreEquivalent(new[] { "pickup-ready", "booking-proposed", "refund-requested" },
            initial.Select(row => row.Kind).ToArray());
        Assert.AreEqual(visit.RequestId, initial.Single(row => row.Kind == "booking-proposed").RequestId);
        Assert.IsEmpty(await service.ReadTradeRemindersAsync("another-buyer", 1, cutoff, Ct));
        var foreign = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            () => service.ReadPendingPaymentOrderAsync("another-buyer", dish.RequestId, Ct));
        Assert.AreEqual(404, foreign.StatusCode);

        await HostedShopCommerce.RecordHostedRefundSubmissionAsync(db, refund, Ct);
        await HostedShopCommerce.RecordHostedRefundSubmissionAsync(db, refund, Ct);
        var submitted = await service.ReadTradeRemindersAsync(buyer, 1, cutoff, Ct);
        Assert.AreEqual(1, submitted.Count(row => row.Kind == "refund-processing"));
        Assert.IsFalse(submitted.Any(row => row.Kind == "refund-confirmed"));

        await db.ExecuteAsync("""
            UPDATE dbo.OccasionGardenReschedule SET Accepted=true,DecidedBy=@actor,DecidedAt=clock_timestamp() WHERE ChangeKey=@change;
            INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES(gen_random_uuid(),'隔离退款账户',0);
            WITH fund AS (
                INSERT INTO dbo.FundTransaction(TransactionKey,FundAccountId,Direction,Amount,SourceType,SourceId,OccurredOnUtc,IdempotencyKey,CreatedBy,BalanceAfter)
                SELECT gen_random_uuid(),Id,2,1,'Refund',@refund,clock_timestamp(),@refund::text,@actor,0
                FROM dbo.FundAccount WHERE Name='隔离退款账户' RETURNING Id
            )
            INSERT INTO dbo.ShopRefund(RefundKey,ShopOrderId,Amount,ReceivableAmount,PrepaidAmount,FundTransactionId,OccurredOnUtc)
                SELECT @refund,r.ShopOrderId,1,0,1,fund.Id,clock_timestamp()
                FROM dbo.HostedCheckoutRequest r CROSS JOIN fund WHERE r.RequestId=@dish;
            """, new { actor, change, refund, dish = dish.RequestId });
        Assert.IsFalse((await service.ReadTradeRemindersAsync(buyer, 1, cutoff, Ct)).Any(row => row.Kind == "refund-confirmed"));
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash,ResultJson)
            VALUES('PlatformRefund',@refund::text,repeat('0',64),'{}'::jsonb);
            """, new { refund });
        var confirmed = await service.ReadTradeRemindersAsync(buyer, 1, cutoff, Ct);
        Assert.AreEqual(1, confirmed.Count(row => row.Kind == "refund-confirmed"));
        Assert.IsFalse(confirmed.Single(row => row.Kind == "refund-confirmed").Detail.Contains("退款到账", StringComparison.Ordinal));
        Assert.AreEqual(1, confirmed.Count(row => row.Kind == "booking-confirmed"));
        Assert.AreEqual(confirmed.Length, confirmed.DistinctBy(row => (row.ShopId, row.EventKey, row.Kind)).Count());
    });

    [TestMethod]
    public Task FiftyBuyersShareOneReservationAndCancelReleasesItOnce() => WithShopAsync(true, async (service, db) =>
    {
        var product = await ProductAsync(db, track: true);
        await PostStockAsync(db, product, 1);
        var buyers = new (string Subject, Guid Person, StoreCheckoutRequest Request)[50];
        for (var index = 0; index < buyers.Length; index++)
        {
            var subject = $"buyer-{index}";
            var cart = await service.ChangeAsync(subject, new(product, 1, 0), Ct);
            buyers[index] = (subject, Guid.NewGuid(), Checkout(cart));
        }

        var outcomes = await Task.WhenAll(buyers.Select(async buyer =>
        {
            try
            {
                return await service.CheckoutAsync(buyer.Subject, buyer.Person, buyer.Request, Ct);
            }
            catch (ShopRegistrationException ex) when (ex.StatusCode == 409)
            {
                return null;
            }
        }));
        Assert.AreEqual(1, outcomes.Count(order => order is not null));
        Assert.AreEqual(49, outcomes.Count(order => order is null));
        var winner = buyers[Array.FindIndex(outcomes, order => order is not null)];
        var replay = await service.CheckoutAsync(winner.Subject, winner.Person, winner.Request, Ct);
        Assert.AreEqual(winner.Request.RequestId, replay.RequestId);
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrderItem"));
        Assert.AreEqual(49, await CountAsync(db, "SELECT count(*) FROM dbo.HostedCartItem"));
        Assert.AreEqual(new Balance(1, 1, 0), await ReadBalanceAsync(db, product));
        Assert.AreEqual(0m, await StockAsync(db, product));
        Assert.AreEqual(1, await CountAsync(db,
            "SELECT count(*) FROM dbo.InventoryReservation WHERE Status=0 AND Quantity=1 AND ExpiresOnUtc IS NOT NULL"));
        Assert.IsNotNull(replay.StockPaymentDeadline);

        var cancellations = await Task.WhenAll(service.CancelAsync(winner.Subject, winner.Request.RequestId, Ct),
            service.CancelAsync(winner.Subject, winner.Request.RequestId, Ct));
        Assert.IsTrue(cancellations.All(order => order.OrderStatus == 4));
        Assert.AreEqual(new Balance(1, 0, 1), await ReadBalanceAsync(db, product));
        Assert.AreEqual(1m, await StockAsync(db, product));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryReservation WHERE Status=2 AND Quantity=0"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Cancel'"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Checkout'"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryLedger"));
    });

    [TestMethod]
    public Task BundleAndSingleItemShareOnlyTrackedDemandAndFreezeOrderSnapshots() => WithShopAsync(true, async (service, db) =>
    {
        var tracked = await ProductAsync(db, track: true);
        var untracked = await ProductAsync(db, track: false);
        var another = await ProductAsync(db, track: true);
        var attribute = Guid.NewGuid();
        await db.ExecuteAsync("""
            UPDATE dbo.Product SET VariantConfiguration=CAST(@json AS jsonb) WHERE Id=@tracked
            """, new
        {
            tracked,
            json = JsonSerializer.Serialize(new { Values = new[] { new { Id = attribute, Attribute = "颜色", Value = "蓝", PriceAdjustment = 0 } } })
        });
        await PostStockAsync(db, tracked, 5);
        await PostStockAsync(db, another, 8);
        var bundle = await db.ExecuteScalarAsync<long>("INSERT INTO dbo.ShopBundle(Name,TotalPrice) VALUES('混合套餐',9) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopBundleLine(BundleId,ProductId,Quantity) VALUES(@bundle,@tracked,2),(@bundle,@untracked,3),(@bundle,@another,1)
            """, new { bundle, tracked, untracked, another });
        Assert.AreEqual(2, (await service.GetBundlesAsync(Ct)).Single().AvailableStock);
        var cart = await service.ChangeAsync("mixed", new(tracked, 1, 0) { AttributeValueIds = [attribute] }, Ct);
        cart = await service.ChangeAsync("mixed", new(untracked, 1, cart.Revision), Ct);
        cart = await service.ChangeAsync("mixed", new(0, 2, cart.Revision) { BundleId = bundle }, Ct);
        Assert.IsTrue(cart.CanCheckout);
        var request = Checkout(cart);
        var order = await service.CheckoutAsync("mixed", Guid.NewGuid(), request, Ct);
        Assert.HasCount(3, order.Items.Single(line => line.ProductId == 0).Components);
        Assert.AreEqual("蓝", order.Items.Single(line => line.ProductId == tracked).Attributes.Single().Value);
        Assert.AreEqual(new Balance(5, 5, 0), await ReadBalanceAsync(db, tracked));
        Assert.AreEqual(new Balance(8, 2, 6), await ReadBalanceAsync(db, another));
        Assert.AreEqual(0m, await StockAsync(db, untracked));
        Assert.AreEqual(2, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryReservation"));
        Assert.AreEqual(3, await CountAsync(db, "SELECT count(*) FROM dbo.HostedBundleReservation"));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT IsBundle AND TrackInventorySnapshot AND AttributeSnapshotJson IS NULL
               AND BundleSnapshotJson::jsonb @> jsonb_build_array(
                   jsonb_build_object('ProductId',@untracked,'Quantity',3,'TrackInventory',false))
            FROM dbo.ShopOrderItem WHERE ProductId IS NULL
            """, new { untracked }));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
            SELECT NOT IsBundle AND NOT TrackInventorySnapshot AND BundleSnapshotJson IS NULL
            FROM dbo.ShopOrderItem WHERE ProductId=@untracked
            """, new { untracked }));

        await db.ExecuteAsync("UPDATE dbo.ShopBundleLine SET Quantity=9 WHERE BundleId=@bundle", new { bundle });
        await service.CancelAsync("mixed", request.RequestId, Ct);
        Assert.AreEqual(new Balance(5, 0, 5), await ReadBalanceAsync(db, tracked));
        Assert.AreEqual(new Balance(8, 0, 8), await ReadBalanceAsync(db, another));

        var fresh = await service.ChangeAsync("untracked", new(untracked, 1, 0), Ct);
        Assert.IsTrue(fresh.CanCheckout);
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false WHERE Id=@untracked", new { untracked });
        Assert.IsFalse((await service.GetCartAsync("untracked", Ct)).CanCheckout);
        Assert.AreEqual(409, (await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() =>
            service.CheckoutAsync("untracked", Guid.NewGuid(), Checkout(fresh), Ct))).StatusCode);
        Assert.IsEmpty(await service.GetBundlesAsync(Ct));
    });

    [TestMethod]
    public Task LostAvailabilityBlocksCheckoutWithoutPartialOrderOrReservation() => WithShopAsync(true, async (service, db) =>
    {
        var first = await ProductAsync(db, track: true);
        var second = await ProductAsync(db, track: true);
        await PostStockAsync(db, first, 2);
        await PostStockAsync(db, second, 2);
        var cart = await service.ChangeAsync("rollback", new(first, 1, 0), Ct);
        cart = await service.ChangeAsync("rollback", new(second, 1, cart.Revision), Ct);
        var request = Checkout(cart);
        await db.ExecuteAsync("SELECT * FROM dbo.inventory_post(@second,(SELECT Id FROM dbo.Warehouse WHERE IsDefault),-2,1,'Adjustment',gen_random_uuid(),NULL,gen_random_uuid()::text,NULL,NULL)",new{second});
        var error = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
            () => service.CheckoutAsync("rollback", Guid.NewGuid(), request, Ct));
        Assert.AreEqual(409, error.StatusCode);
        StringAssert.Contains(error.Message,"库存不足");
        Assert.AreEqual(new Balance(2, 0, 2), await ReadBalanceAsync(db, first));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrderItem"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.HostedCheckoutRequest"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryReservation"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.DocumentAudit"));
        Assert.AreEqual(2, await CountAsync(db, "SELECT count(*) FROM dbo.HostedCartItem"));
        Assert.AreEqual(cart.Revision, (await service.GetCartAsync("rollback", Ct)).Revision);
    });

    [TestMethod]
    public Task UninitializedShopKeepsCartReadOnlyForStockAndRejectsNewCheckout() => WithShopAsync(false, async (service, db) =>
    {
        var product = await ProductAsync(db, track: false, legacyStock: 5);
        var cart = await service.ChangeAsync("legacy", new(product, 2, 0), Ct);
        var request = Checkout(cart);
        foreach(var mode in new[]{1,2})
        {
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=@mode WHERE Id=1",new{mode});
            await Assert.ThrowsExactlyAsync<ShopWritePausedException>(()=>service.CheckoutAsync("legacy",Guid.NewGuid(),request,Ct));
        }
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0 WHERE Id=1");
        var error=await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>service.CheckoutAsync("legacy",Guid.NewGuid(),request,Ct));
        Assert.AreEqual(409,error.StatusCode);Assert.AreEqual("inventory_not_enabled",error.Type);
        Assert.AreEqual(5m,await StockAsync(db,product));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.HasCount(1,(await service.GetCartAsync("legacy",Ct)).Items);
    });

    [TestMethod]
    public Task UninitializedShopCanReadExistingOrderButCannotCancelAndRestoreStock() => WithShopAsync(true, async (service,db)=>
    {
        var product=await ProductAsync(db,track:false,legacyStock:5);
        var cart=await service.ChangeAsync("history",new(product,1,0),Ct);
        var request=Checkout(cart);
        await service.CheckoutAsync("history",Guid.NewGuid(),request,Ct);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false WHERE Id=1");
        Assert.HasCount(1,await service.OrdersAsync("history",Ct));
        var error=await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>service.CancelAsync("history",request.RequestId,Ct));
        Assert.AreEqual("inventory_not_enabled",error.Type);
        var paymentError=await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>service.GetPaymentShopKeyAsync(Ct));
        Assert.AreEqual("inventory_not_enabled",paymentError.Type);
        Assert.AreEqual(1,await CountAsync(db,"SELECT count(*) FROM dbo.ShopOrder WHERE OrderStatus=1"));
        Assert.AreEqual(5m,await StockAsync(db,product));
    });

    [TestMethod]
    public Task EnabledShopRejectsMissingReservationsExcludedHistoryAndPartialFulfilment() => WithShopAsync(true, async (service, db) =>
    {
        var product = await ProductAsync(db, track: true);
        await PostStockAsync(db, product, 5);
        var cart = await service.ChangeAsync("guarded", new(product, 2, 0), Ct);
        var request = Checkout(cart);
        await service.CheckoutAsync("guarded", Guid.NewGuid(), request, Ct);

        foreach (var decision in new[] { "Ignore", "AlreadyShipped" })
        {
            await db.ExecuteAsync("""
                INSERT INTO dbo.OpeningOrderReview(ShopOrderId,Decision,Reason,ReviewedBy)
                SELECT Id,@decision,'test',gen_random_uuid() FROM dbo.ShopOrder
                ON CONFLICT (ShopOrderId) DO UPDATE SET Decision=EXCLUDED.Decision
                """, new { decision });
            await AssertCannotCancelAsync();
        }
        await db.ExecuteAsync("DELETE FROM dbo.OpeningOrderReview");
        // Simulate a missing reservation, then restore it before testing partial consumption.
        await db.ExecuteAsync("DELETE FROM dbo.InventoryReservation");
        await AssertCannotCancelAsync();
        Assert.AreEqual(3m, await StockAsync(db, product));
        await db.ExecuteAsync("""
            INSERT INTO dbo.InventoryReservation(ProductId,WarehouseId,ShopOrderId,Quantity)
            SELECT b.ProductId,b.WarehouseId,o.Id,2 FROM dbo.InventoryBalance b CROSS JOIN dbo.ShopOrder o
            """);
        await db.ExecuteAsync("""
            SELECT consumed.ledger_id FROM dbo.InventoryReservation r
            CROSS JOIN LATERAL dbo.inventory_consume(r.Id,r.ProductId,1,gen_random_uuid(),gen_random_uuid(),NULL) consumed
            """);
        await AssertCannotCancelAsync();
        Assert.AreEqual(new Balance(4, 1, 3), await ReadBalanceAsync(db, product));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.DocumentAudit WHERE Action='Cancel'"));

        async Task AssertCannotCancelAsync()
        {
            var error = await Assert.ThrowsExactlyAsync<ShopOperationException>(
                () => service.CancelAsync("guarded", request.RequestId, Ct));
            Assert.AreEqual("invalid_state", error.Type);
            Assert.AreEqual(409, error.StatusCode);
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT OrderStatus::int FROM dbo.ShopOrder"));
        }
    });

    [TestMethod]
    public Task EnabledCheckoutWithoutDefaultWarehouseFailsWithoutCreatingOrder() => WithShopAsync(true, async (service, db) =>
    {
        var product = await ProductAsync(db, track: true);
        await PostStockAsync(db, product, 2);
        var cart = await service.ChangeAsync("missing-warehouse", new(product, 1, 0), Ct);
        // Checkout reads availability again. Lose the warehouse only after that read, at order insert,
        // to exercise the reservation failure and transaction rollback rather than the earlier 409 guard.
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.test_lose_checkout_warehouse() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                UPDATE dbo.Warehouse SET IsDefault=false WHERE IsDefault;
                RETURN NEW;
            END; $$;
            CREATE TRIGGER test_lose_checkout_warehouse BEFORE INSERT ON dbo.ShopOrder
                FOR EACH ROW EXECUTE FUNCTION dbo.test_lose_checkout_warehouse();
            """);
        var error = await Assert.ThrowsExactlyAsync<ShopOperationException>(
            () => service.CheckoutAsync("missing-warehouse", Guid.NewGuid(), Checkout(cart), Ct));
        Assert.AreEqual(503, error.StatusCode);
        Assert.AreEqual("platform_unavailable", error.Type);
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryReservation"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.HostedCartItem"));
        Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.Warehouse WHERE IsDefault AND IsActive"));
    });

    [TestMethod]
    public Task BusinessOnlyDeliveryAndCancellationCannotBothSucceed() => WithShopAsync(true, async (service, db) =>
    {
        var product = await ProductAsync(db, track: false);
        var cart = await service.ChangeAsync("race-sales", new(product, 2, 0), Ct);
        var request = Checkout(cart);
        await service.CheckoutAsync("race-sales", Guid.NewGuid(), request, Ct);
        var item = await db.QuerySingleAsync<(long OrderId, long ItemId)>(
            "SELECT ShopOrderId,Id FROM dbo.ShopOrderItem");
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var delivery = AttemptAsync(async () =>
        {
            await using var writer = new NpgsqlConnection(db.ConnectionString);
            await writer.OpenAsync(Ct);
            await ShopSales.DeliverAsync(writer, item.OrderId, "race-delivery",
                new(warehouse, null, null, [new(item.ItemId, 1)]), Guid.NewGuid(), Ct);
        });
        var cancellation = AttemptAsync(() => service.CancelAsync("race-sales", request.RequestId, Ct));
        var outcomes = await Task.WhenAll(delivery, cancellation);
        Assert.AreEqual(1, outcomes.Count(success => success));

        if (outcomes[0])
        {
            Assert.AreEqual(1, await CountAsync(db, "SELECT count(*) FROM dbo.SalesDeliveryItem"));
            Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.InventoryReservation"));
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false");
            Assert.IsFalse(await AttemptAsync(() => service.CancelAsync("race-sales", request.RequestId, Ct)));
        }
        else
        {
            Assert.AreEqual(4, await db.ExecuteScalarAsync<int>("SELECT OrderStatus::int FROM dbo.ShopOrder"));
            Assert.AreEqual(0, await CountAsync(db, "SELECT count(*) FROM dbo.SalesDelivery"));
        }

        async Task<bool> AttemptAsync(Func<Task> action)
        {
            try
            {
                await action();
                return true;
            }
            catch (ShopOperationException error) when (error.StatusCode == 409 && error.Type == "invalid_state")
            {
                return false;
            }
        }
    });


    private async Task WithShopAsync(bool inventoryEnabled, Func<HostedShopCommerce, NpgsqlConnection, Task> test)
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION")
            ?? Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
            Assert.Inconclusive("Set ESHOP_TEST_SHOP_CONNECTION for isolated hosted reservation tests.");
        var database = "eshop_p004_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres", Pooling = false, PersistSecurityInfo = true
        };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(Ct);
        await admin.ExecuteAsync(new CommandDefinition($"CREATE DATABASE \"{database}\"", cancellationToken: Ct));
        try
        {
            settings.Database = database;
            await using var db = new NpgsqlConnection(settings.ConnectionString);
            await db.OpenAsync(Ct);
            using var schema = typeof(HostedShopCommerce).Assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            using var reader = new StreamReader(schema);
            await db.ExecuteAsync(new CommandDefinition(await reader.ReadToEndAsync(Ct), cancellationToken: Ct));
            await db.ExecuteAsync("""
                INSERT INTO dbo.DatabaseVersion(Version, Description) VALUES (1, 'Test base schema');
                INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,
                    OwnerUsername,Name,PlatformBaseUrl)
                VALUES(1,gen_random_uuid(),1,1,gen_random_uuid(),'owner','Test shop','https://platform.test')
                """);
            await ShopSchemaMigrator.EnsureAsync(db, Ct);
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=@inventoryEnabled", new { inventoryEnabled });
            await test(new HostedShopCommerce(settings.ConnectionString), db);
        }
        finally
        {
            ShopSchemaMigrator.ResetCacheForTests();
            await admin.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private static StoreCheckoutRequest Checkout(StoreCart cart) =>
        new(Guid.NewGuid(), cart.Revision, cart.Total, new("测试收件人", "1234567", "测试地址")) { ExpectedQuote = cart.Quote };

    private static Task<int> ProductAsync(NpgsqlConnection db, bool track, decimal legacyStock = 0) =>
        db.ExecuteScalarAsync<int>("""
            INSERT INTO dbo.Product(Name,Price,StockQuantity,Published,TrackInventory)
            VALUES('测试商品',2,@legacyStock,true,@track) RETURNING Id::int
            """, new { track, legacyStock });

    private static Task PostStockAsync(NpgsqlConnection db, int product, decimal quantity) =>
        db.ExecuteAsync("""
            SELECT * FROM dbo.inventory_post(@product,(SELECT Id FROM dbo.Warehouse WHERE IsDefault),
                @quantity,1,'Initial',gen_random_uuid(),NULL,gen_random_uuid()::text,NULL,NULL)
            """, new { product, quantity });

    private static Task<int> CountAsync(NpgsqlConnection db, string sql) => db.ExecuteScalarAsync<int>(sql);

    private static Task<decimal> StockAsync(NpgsqlConnection db, int product) =>
        db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product WHERE Id=@product", new { product });

    private static Task<Balance> ReadBalanceAsync(NpgsqlConnection db, int product) =>
        db.QuerySingleAsync<Balance>("""
            SELECT QuantityOnHand,QuantityReserved,QuantityAvailable FROM dbo.InventoryBalance WHERE ProductId=@product
            """, new { product });

    private sealed record Balance(decimal QuantityOnHand, decimal QuantityReserved, decimal QuantityAvailable);
}
