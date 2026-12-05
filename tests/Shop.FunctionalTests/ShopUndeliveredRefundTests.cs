using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow("G01", 1)]
    [DataRow("G02", 1)]
    [DataRow("G03", 1)]
    [DataRow("G04", 10)]
    [DataRow("G05", 1)]
    [DataRow("G06", 1)]
    [DataRow("G07", 1)]
    public Task PhysicalTradeRefundPreservesOriginalStockAndPayment(string scenario, int unitsPerPackage) =>
        VerifyTradeAsync(scenario,unitsPerPackage);

    [TestMethod]
    public Task HotDishG08UsesStandardCheckoutAndRefundsTheMissingPlate() => VerifyTradeAsync("G08", 1);

    [TestMethod]
    public Task CourierTradeRequiresHandoverAndReconcilesOriginalPayment() => VerifyTradeAsync("S01",0);

    [TestMethod]
    public Task CleaningTradeReservesTimeAndSettlesConfirmedService() => VerifyTradeAsync("S02",0);

    [TestMethod]
    public Task MovingTradeLocksQuoteAndRequiresCustomerChangeApproval() => VerifyTradeAsync("S03",0);

    [TestMethod]
    public Task RepairTradeSettlesVisitLaborAndPartsSeparately() => VerifyTradeAsync("S04",0);

    [TestMethod]
    public Task ApplianceRepairRequiresPaidAdditionsAndRefundsEachOriginalPayment() => VerifyTradeAsync("S04",0,applianceRepair:true);

    [TestMethod]
    [DataRow("S05")]
    [DataRow("S06")]
    public Task CrewTradeChecksScheduleHoursAndOriginalPayment(string category)=>VerifyTradeAsync(category,0);

    [TestMethod]
    public Task ConsultationTradeChecksQualificationTimingAndRefund()=>VerifyTradeAsync("S07",0);

    [TestMethod]
    [DataRow("S08")]
    [DataRow("S09")]
    [DataRow("S10")]
    public Task DocumentTradePreservesMaterialRightsAndOriginalRefund(string category)=>VerifyTradeAsync(category,0);

    [TestMethod]
    [DataRow("S11")]
    [DataRow("S12")]
    public Task ReferralTradeSeparatesIntroductionAndVerifiedResult(string category)=>VerifyTradeAsync(category,0);

    [TestMethod]
    [DataRow("S13")]
    [DataRow("S14")]
    public Task EventTradeChecksIndividualAdmissionsAndOriginalRefund(string category)=>VerifyTradeAsync(category,0);

    [TestMethod]
    [DataRow("S15")]
    [DataRow("S16")]
    [DataRow("S17")]
    [DataRow("S18")]
    public Task OccasionTradeChecksScheduleSubstitutionsAndOriginalRefund(string category)=>VerifyTradeAsync(category,0);

    private Task VerifyTradeAsync(string scenario,int unitsPerPackage,bool applianceRepair=false,bool repairBrowser=false,
        bool housingBrowser=false,bool inspectionBrowser=false,bool sampleRefundSupplement=false,string? cleaningUnit=null,bool listingTrial=false,
        bool shortPickup=false,bool wrongHandoff=false,bool gardenDispute=false,bool fulfillmentUi=false,bool boardingNativePhotos=false,
        bool afterSaleScreens=false,bool transcriptSpecialty=false,bool gardenTermination=false,bool maintenanceRenewal=false,bool transcriptClients=false,
        bool orderWitness=false) => WithShopsAsync(async fixture =>
    {
        var unique = scenario is "G02" or "G03";
        var hotDish = scenario == "G08";
        var random = CommerceRandom(scenario);
        var executable = Environment.GetEnvironmentVariable("ESHOP_TEST_MOCKPAY_DLL");
        if (string.IsNullOrWhiteSpace(executable)) Assert.Inconclusive("Set ESHOP_TEST_MOCKPAY_DLL.");
        var samples=scenario is "S19" or "S20" or "S21" or "S23" or "S24" or "S26" or "S27" or "S29" or "S30" or "S31" or "S32";
        var serviceClock = samples || listingTrial || scenario is "S02" or "S05" or "S06" or "S07" or "S08" or "S09" or "S10" or "S11" or "S12" or "S13" or "S14" or "S15" or "S16" or "S17" or "S18" or "S22" ? new CleaningTestClock(DateTimeOffset.UtcNow) : null;
        var transcriptExpiryBrowser=transcriptSpecialty && Environment.GetEnvironmentVariable("ESHOP_TEST_S22_EXPIRY_WEB")=="1";
        var actors = orderWitness || repairBrowser || housingBrowser || inspectionBrowser || samples || listingTrial || scenario=="S22" && (afterSaleScreens || transcriptExpiryBrowser)
            ? NewRepairBrowserActors() : null;
        var fulfillmentClockKey = fulfillmentUi && (scenario is "S21" or "S27" || scenario is ("G08" or "G09" or "G10" or "G11" or "S19" or "S20" or "S22" or "S23" or "S24" or "S26" or "S29" or "S30" or "S31" or "S32") && afterSaleScreens)
            ? Guid.NewGuid().ToString("N") : null;
        if (fulfillmentClockKey is not null && scenario is ("S20" or "S21"))
            actors!["careworker"] = new(Guid.NewGuid(), Guid.NewGuid().ToString("N"));
        if (fulfillmentClockKey is not null && scenario == "S27")
            actors!["pickup"] = new(OtherOwner, Guid.NewGuid().ToString("N"));
        var referralClock = housingBrowser ? new HousingBrowserClock() : null;
        if (housingBrowser) actors!["landlord"] = new(Guid.NewGuid(), Guid.NewGuid().ToString("N"));
        await using var host = await OpenHostedAsync(fixture, loopback: true, timeProvider: (TimeProvider?)referralClock ?? serviceClock,
            browserTokens: actors?.Values.ToDictionary(a => a.Token, a => a.Person), fulfillmentClockKey: fulfillmentClockKey);
        host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName = Environments.Development;
        var settings = host.Services.GetRequiredService<IConfiguration>();
        var secret = Guid.NewGuid().ToString("N");
        settings["StockPayments:ShopSecret"] = secret;
        settings["RefundCallbacks:ShopSecret"] = secret;
        settings["RefundCallbacks:RequireEventEnvelope"] = "true";
        settings["LocalCommerce:OrderDisputesEnabled"] = "true";
        settings["LocalCommerce:UniquePhysicalGoodsEnabled"] = "true";
        settings["LocalCommerce:SpecializedPhysicalGoodsEnabled"] = "true";
        settings["LocalCommerce:CourierEnabled"] = "true";
        settings["LocalCommerce:CleaningEnabled"] = "true";
        settings["LocalCommerce:MovingEnabled"] = "true";
        settings["LocalCommerce:RepairEnabled"] = "true";
        settings["LocalCommerce:CrewEnabled"] = "true";
        settings["LocalCommerce:DocumentServicesEnabled"] = "true";
        settings["LocalCommerce:ReferralsEnabled"] = "true";
        settings["LocalCommerce:EventsEnabled"] = "true";
        settings["LocalCommerce:OccasionsEnabled"] = "true";
        var gateway = FreeLoopbackUri();
        settings["Payments:Gateway:BaseUrl"] = gateway.AbsoluteUri;

        using var api = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
        using var pay = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = gateway };
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var warehouseId = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var percentage = random.Next(5, 19);
        var coupon = RandomPrice(random, 201, 1099);
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountingPeriod(Year,Month)
            VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int)
            ON CONFLICT DO NOTHING;
            INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled)
            VALUES('PAPER10','纸品验收折扣',true,@percentage,true),('BOX10','整箱验收抵扣',false,@coupon,true);
            """, new { percentage, coupon });
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        start.ArgumentList.Add(executable!);
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["MockPay__BaseUrl"] = gateway.AbsoluteUri;
        start.Environment["MockPay__CallbackOrigin"] = host.Urls.Single();
        start.Environment["MockPay__Secret"] = secret;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        try
        {
            await WaitAsync(async () =>
            {
                if (process.HasExited) throw new InvalidOperationException(await stderr);
                try { using var ping = await pay.GetAsync("/admin", Ct); return ping.IsSuccessStatusCode; }
                catch (HttpRequestException) { return false; }
            });

            if (actors is not null)
            {
                if(orderWitness) await VerifyOrderWitnessClientsAsync(api,fixture.Platform,db,gateway,actors,settings);
                else if(fulfillmentUi && scenario is not ("G08" or "G09" or "G10" or "G11" or "S19" or "S21" or "S22" or "S24" or "S26" or "S27" or "S29" or "S30" or "S31" or "S32")) await VerifyFulfillmentScreensAsync(scenario,api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,afterSaleScreens ? fulfillmentClockKey : null);
                else if(scenario=="S20") await VerifyDelegationOrdersAsync(api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,listingTrial);
                else if(scenario=="S21") await VerifyCareVisitsAsync(api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,listingTrial,fulfillmentClockKey,afterSaleScreens);
                else if(scenario=="S22") await VerifyDocumentServiceOrdersAsync(scenario,api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync,actors,fulfillmentClockKey,transcriptSpecialty,transcriptClients);
                else if(scenario=="S23") await VerifyStoreInspectionAsync(api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,listingTrial);
                else if(scenario=="S24") await VerifyGardenVisitsAsync(api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,listingTrial,gardenDispute,fulfillmentClockKey,gardenTermination);
                else if(scenario=="S26") await VerifyMonthlyMaintenanceAsync(api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,listingTrial,fulfillmentClockKey,maintenanceRenewal);
                else if(scenario=="S27") await VerifyBoardingAsync(api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,listingTrial,fulfillmentClockKey,boardingNativePhotos,afterSaleScreens);
                else if(listingTrial) await VerifyListingTrialAsync(scenario,api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,shortPickup,wrongHandoff,cleaningUnit,fulfillmentClockKey);
                else if(samples) await VerifySampleServiceAsync(scenario,api,db,gateway,actors,settings,serviceClock!,PayAsync,WaitAsync,sampleRefundSupplement,cleaningUnit,fulfillmentClockKey);
                else if (referralClock is not null) await VerifyHousingFromBrowserAsync(api, db, gateway, actors, referralClock);
                else if(inspectionBrowser) await VerifyInspectionFromBrowserAsync(api,db,gateway,actors,settings,PayAsync,afterSaleScreens);
                else await VerifyRepairFromBrowserAsync(api, db, gateway, actors);
                return;
            }

            const string root = "/api/hosted-shops/1";
            const string commerce = root + "/commerce";
            if (scenario == "G09")
            {
                await VerifyRiceMealOrdersAsync(api,db,warehouseId,gateway,PayAsync,WaitAsync);
                return;
            }
            if (scenario is "G10" or "G11")
            {
                await VerifyFoodOrderAsync(scenario,api,db,warehouseId,gateway,PayAsync,WaitAsync);
                return;
            }
            if (scenario=="S02")
            {
                await VerifyCleaningOrdersAsync(api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync);
                return;
            }
            if (scenario=="S01")
            {
                await VerifyCourierOrderAsync(api,db,settings,gateway,random,PayAsync,WaitAsync);
                return;
            }
            if (scenario=="S03")
            {
                await VerifyMovingOrdersAsync(api,db,settings,gateway,random,PayAsync,WaitAsync);
                return;
            }
            if (scenario=="S04")
            {
                await VerifyRepairOrdersAsync(api,db,settings,gateway,random,PayAsync,WaitAsync,applianceRepair);
                return;
            }
            if(scenario is "S05" or "S06")
            {
                await VerifyCrewOrdersAsync(scenario,api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync);
                return;
            }
            if(scenario=="S07")
            {
                await VerifyConsultationOrdersAsync(api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync);
                return;
            }
            if(scenario is "S08" or "S09" or "S10" or "S22")
            {
                await VerifyDocumentServiceOrdersAsync(scenario,api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync,transcriptSpecialty:transcriptSpecialty);
                return;
            }
            if(scenario is "S11" or "S12")
            {
                await VerifyReferralOrdersAsync(scenario,api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync);
                return;
            }
            if(scenario is "S13" or "S14")
            {
                await VerifyEventOrdersAsync(scenario,api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync);
                return;
            }
            if(scenario is "S15" or "S16" or "S17" or "S18")
            {
                await VerifyOccasionOrdersAsync(scenario,api,db,settings,gateway,random,serviceClock!,PayAsync,WaitAsync);
                return;
            }
            if (unique)
            {
                await VerifyUniquePhysicalGoodAsync(scenario, api, db, warehouseId, random, PayAsync, WaitAsync);
                return;
            }
            if (scenario is "G05" or "G06" or "G07")
            {
                if(TestContext.TestName==nameof(FilterInstallationG06PostsDeliveryAndRefundsOnlyInstallation))
                {
                    settings["LocalCommerce:FilterInstallationMockAccountingEnabled"]="true";
                    await VerifyFilterInstallationAccountingAsync(api,db,gateway,warehouseId,PayAsync,WaitAsync);
                    return;
                }
                await VerifyLocalPhysicalOrderAsync(scenario,api,db,warehouseId,random,PayAsync,WaitAsync);
                return;
            }
            var buyer = Guid.NewGuid();
            var orderKey = Guid.NewGuid();
            var wholesale = scenario == "G04";
            if (wholesale) unitsPerPackage = random.Next(6, 17);
            var ordered = hotDish ? 2 : wholesale ? 3 : random.Next(2, 6);
            var missing = ordered - 1;
            var unitPrice = hotDish ? 18m : RandomPrice(random, 2099, 4599);
            var subtotal = unitPrice * ordered;
            var discount = hotDish ? 0m : wholesale ? coupon : Money(subtotal * percentage / 100);
            var net = subtotal - discount;
            var expectedRefund = net - Money(net / ordered);
            var productPrice = wholesale ? RandomPrice(random, 249, 899) : unitPrice;
            var itemName = hotDish ? "番茄炒蛋（盘）" : wholesale ? "办公耗材｜快递纸箱（件）" : "家清纸品｜抽纸一提";
            if (hotDish)
            {
                var drafts = root + "/api/listing-templates";
                var templates = await ReadAsync(HttpMethod.Get, drafts, Owner);
                var template = templates.Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
                    .Single(template => template.Code == scenario);
                var fields = template.Fields.Where(field => field.Required).ToDictionary(field => field.Key, Sample);
                fields["price"] = "18.00";
                fields["dish_portion"] = "300克／盘";
                var draftKey = Guid.NewGuid();
                var draft = await ReadAsync(HttpMethod.Put, $"{drafts}/drafts/{draftKey:D}", Owner,
                    new SaveListingEditDraft(scenario, template.Version, itemName, fields, 0));
                Assert.AreEqual(0, draft.GetProperty("missingFields").GetArrayLength());
                Assert.AreEqual("18.00", draft.GetProperty("fields").GetProperty("price").GetString());
                TestContext.WriteLine($"DISH_DRAFT\t{draftKey:D}\t{template.Version}");
            }
            var productId = await CreateStockedDraftAsync(api,itemName,productPrice,warehouseId,10 * unitsPerPackage);
            await PublishPhysicalDraftAsync(api,scenario,productId,buyer,productPrice);
            var box = new { id = 0, name = $"快递纸箱整箱（{unitsPerPackage}件）", totalPrice = unitPrice + 2,
                lines = new[] { new { productId, quantity = unitsPerPackage } }, priceTiers = new[] { new { minimumQuantity = 3, unitPrice } } };
            long? bundleId = wholesale ? (await ReadAsync(HttpMethod.Post, root + "/api/bundles", Owner, box)).GetProperty("id").GetInt64() : null;
            var cart = await ReadAsync(HttpMethod.Put, commerce + "/cart", buyer,
                new { productId = bundleId.HasValue ? 0 : productId, bundleId, quantity = wholesale ? 1 : ordered, expectedRevision = 0 });
            if (wholesale)
            {
                Assert.AreEqual(box.totalPrice, cart.GetProperty("total").GetDecimal());
                cart = await ReadAsync(HttpMethod.Put, commerce + "/cart", buyer,
                    new { productId = 0, bundleId, quantity = ordered, expectedRevision = cart.GetProperty("revision").GetInt64() });
                Assert.AreEqual(unitPrice, cart.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal());
            }
            Assert.AreEqual(subtotal, cart.GetProperty("total").GetDecimal());
            if (!hotDish)
                cart = await ReadAsync(HttpMethod.Put, commerce + "/cart/coupon", buyer,
                    new { code = wholesale ? "BOX10" : "PAPER10", expectedRevision = cart.GetProperty("revision").GetInt64() });
            Assert.AreEqual(net, cart.GetProperty("total").GetDecimal());
            var checkout = new
            {
                requestId = orderKey, revision = cart.GetProperty("revision").GetInt64(), expectedTotal = net,
                expectedQuote = cart.GetProperty("quote").GetString(),
                shipping = new { recipient = "验收客户", phone = "10000000000", address = "隔离测试交付地址" }
            };
            if (wholesale)
            {
                var management = $"{root}/api/bundles/{bundleId}";
                await ReadAsync(HttpMethod.Put, management, Owner, new
                {
                    box.id, box.name, box.totalPrice, box.lines, priceTiers = new[] { new { minimumQuantity = 3, unitPrice = unitPrice - 1 } }
                });
                await ExpectAsync(HttpMethod.Post, commerce + "/checkout", buyer, HttpStatusCode.Conflict, checkout);
                await ReadAsync(HttpMethod.Put, management, Owner, box);
            }
            await PayAsync(await ReadAsync(HttpMethod.Post, commerce + "/checkout", buyer, checkout), orderKey);
            var stockAfterPayment = new StockBalance((10 - ordered) * unitsPerPackage, 0,
                (10 - ordered) * unitsPerPackage, (10 - ordered) * unitsPerPackage * 3);
            Assert.AreEqual(stockAfterPayment, await StockAsync(db, productId));

            var line = await db.QuerySingleAsync<PaperOrderLine>("""
                SELECT o.Id AS OrderId,i.Id AS LineId FROM dbo.ShopOrder o JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                """, new { orderKey });
            var orders = $"{root}/api/shop/orders/{line.OrderId}";
            var deliveries = orders + "/deliveries";
            var onePack = new { warehouseId, lines = new[] { new { orderItemId = line.LineId, quantity = 1 } } };
            var delivery = await ReadAsync(HttpMethod.Post, deliveries, Owner, onePack, "deliver-one-pack");
            Assert.AreEqual(1, delivery.GetProperty("deliveryStatus").GetInt32());
            Assert.AreEqual(stockAfterPayment, await StockAsync(db, productId));

            var dispute = $"{commerce}/orders/{orderKey}/dispute";
            var review = $"{root}/api/order-dispute-review/{orderKey}";
            var opened = await ReadAsync(HttpMethod.Post, dispute, buyer,
                new { reason = hotDish ? "已付两盘番茄炒蛋，只收到一盘" : $"购买 {ordered} 件销售包装，仅收到 1 件" });
            await ReadAsync(HttpMethod.Post, dispute + "/evidence", buyer,
                new { requestId = Guid.NewGuid(), statement = hotDish ? "交接清单只签收一盘" : "到货清单只有一个销售包装" });
            await ReadAsync(HttpMethod.Post, $"{root}/api/order-disputes/{orderKey}/evidence", Owner,
                new { requestId = Guid.NewGuid(), statement = hotDish ? "确认只交付一盘，第二盘未出餐" : "仓库只交付了一个销售包装" });
            var refundLines = new[] { new { orderItemId = line.LineId, quantity = missing } };
            await ExpectAsync(HttpMethod.Post, review + "/undelivered/quote", Viewer, HttpStatusCode.Forbidden, new { lines = refundLines });
            await ExpectAsync(HttpMethod.Post, review + "/undelivered/quote", Admin, HttpStatusCode.Conflict,
                new { lines = new[] { new { orderItemId = line.LineId, quantity = ordered } } });
            var quote = await ReadAsync(HttpMethod.Post, review + "/undelivered/quote", Admin, new { lines = refundLines });
            Assert.AreEqual(expectedRefund, quote.GetProperty("amount").GetDecimal());
            await ExpectAsync(HttpMethod.Post, review + "/undelivered", Admin, HttpStatusCode.Conflict,
                new { reason = "未交部分退款", expectedAmount = expectedRefund + 0.01m, lines = refundLines });
            await db.ExecuteAsync("UPDATE dbo.OnlineStockCommit SET QuantityRemaining=0,CostRemaining=0");
            await ExpectAsync(HttpMethod.Post, review + "/undelivered", Admin, HttpStatusCode.Conflict,
                new { reason = "未交部分退款", expectedAmount = expectedRefund, lines = refundLines });
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.UndeliveredRefund"));
            await db.ExecuteAsync("UPDATE dbo.OnlineStockCommit SET QuantityRemaining=@quantity,CostRemaining=@cost",
                new { quantity = missing * unitsPerPackage, cost = missing * unitsPerPackage * 3 });

            settings["Payments:Gateway:BaseUrl"] = FreeLoopbackUri().AbsoluteUri;
            var approval = new { reason = "未交部分退款", expectedAmount = expectedRefund, lines = refundLines };
            var pending = await ReadAsync(HttpMethod.Post, review + "/undelivered", Admin, approval);
            var refundKey = pending.GetProperty("refundKey").GetGuid();
            Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey", new { refundKey }));
            Assert.AreEqual(stockAfterPayment, await StockAsync(db, productId));
            await ExpectAsync(HttpMethod.Post, deliveries, Owner, HttpStatusCode.Conflict, onePack, "refunded-line-locked");
            await ExpectAsync(HttpMethod.Post, review + "/refund", Admin, HttpStatusCode.Conflict, new { refundKey });
            var held = await ReadAsync(HttpMethod.Get, orders, Owner);
            Assert.AreEqual((decimal)missing, held.GetProperty("items")[0].GetProperty("undeliveredRefundPendingQuantity").GetDecimal());

            settings["Payments:Gateway:BaseUrl"] = gateway.AbsoluteUri;
            await db.ExecuteAsync("UPDATE dbo.UndeliveredRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey", new { refundKey });
            var replay = await ReadAsync(HttpMethod.Post, review + "/undelivered", Admin, approval);
            Assert.AreEqual(refundKey, replay.GetProperty("refundKey").GetGuid());
            await WaitAsync(async () => await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey", new { refundKey }) == 1);
            var finished = await ReadAsync(HttpMethod.Post, review + "/refund", Admin, new { refundKey });
            Assert.AreEqual("closed", finished.GetProperty("state").GetString());
            var after = await ReadAsync(HttpMethod.Get, orders, Owner);
            var item = after.GetProperty("items")[0];
            Assert.AreEqual(1m, item.GetProperty("deliveredQuantity").GetDecimal());
            Assert.AreEqual(0m, item.GetProperty("returnedQuantity").GetDecimal());
            Assert.AreEqual((decimal)missing, item.GetProperty("undeliveredRefundedQuantity").GetDecimal());
            Assert.AreEqual(0m, item.GetProperty("availableToDeliver").GetDecimal());
            Assert.AreEqual(new StockBalance(9 * unitsPerPackage, 0, 9 * unitsPerPackage, 27 * unitsPerPackage), await StockAsync(db, productId));
            var posted = await db.QuerySingleAsync<PaperRefundLedger>("""
                SELECT r.Amount,r.ReceivableAmount,r.PrepaidAmount,o.PrepaidAmount AS PrepaidRemaining,
                    o.Deliverystatus::int AS DeliveryStatus,l.Quantity,l.Amount AS RestoredCost,l.Id AS InventoryLedgerId,r.FundTransactionId,
                    (SELECT count(*)::int FROM dbo.SalesReturn sr WHERE sr.ShopOrderId=o.Id) AS Returns
                FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                JOIN dbo.InventoryLedger l ON l.SourceId=r.RefundKey WHERE r.RefundKey=@refundKey
                """, new { refundKey });
            Assert.AreEqual(expectedRefund, posted.Amount);
            Assert.AreEqual(0m, posted.ReceivableAmount);
            Assert.AreEqual(expectedRefund, posted.PrepaidAmount);
            Assert.AreEqual(0m, posted.PrepaidRemaining);
            Assert.AreEqual(2, posted.DeliveryStatus);
            Assert.AreEqual((decimal)(missing * unitsPerPackage), posted.Quantity);
            Assert.AreEqual(3m * missing * unitsPerPackage, posted.RestoredCost);
            Assert.AreEqual(0, posted.Returns);
            await ExpectAsync(HttpMethod.Post, deliveries, Owner, HttpStatusCode.Conflict, onePack, "refunded-line-final");
            var completed = await ReadAsync(HttpMethod.Post, orders + "/complete", Owner, null, "complete-with-partial-refund");
            Assert.AreEqual(6, completed.GetProperty("orderStatus").GetInt32());
            TestContext.WriteLine($"PHYSICAL\t{scenario}\t{orderKey}\t{delivery.GetProperty("deliveryKey").GetGuid()}\t{opened.GetProperty("id").GetGuid()}\t{refundKey}\t{net:F2}\t{expectedRefund:F2}\t{posted.InventoryLedgerId}\t{posted.FundTransactionId}\t{posted.Quantity}");
            TestContext.WriteLine($"COMMERCE_INPUT\t{scenario}\t{ordered}\t{unitsPerPackage}\t{unitPrice:F2}\t{discount:F2}");
            if (hotDish)
            {
                var paymentKey = await db.QuerySingleAsync<Guid>(
                    "SELECT PaymentKey FROM dbo.OnlineStockPayment WHERE ShopOrderId=@OrderId AND Status='Applied'", new { line.OrderId });
                await VerifyGatewayRefundAsync(gateway, paymentKey, orderKey, expectedRefund);
                TestContext.WriteLine($"DISH_PAYMENT\t{paymentKey:D}");
            }
            if (wholesale) await VerifyReceivedReturnAsync();

            async Task PayAsync(JsonElement order, Guid key)
            {
                var payUrl = order.GetProperty("payUrl").GetString()!;
                var page = await pay.GetStringAsync(payUrl, Ct);
                var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
                Assert.IsFalse(string.IsNullOrWhiteSpace(token));
                var copies = random.Next(1,3);
                TestContext.WriteLine($"COMMERCE_CALLBACK\t{scenario}\t{key}\t{copies}");
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token), ["outcome"] = "success", ["delay"] = "0",
                    ["copies"] = copies.ToString(System.Globalization.CultureInfo.InvariantCulture)
                });
                using var payment = await pay.PostAsync(payUrl + "/confirm", form, Ct);
                Assert.AreEqual(HttpStatusCode.Redirect, payment.StatusCode, await payment.Content.ReadAsStringAsync(Ct));
                await WaitAsync(async () => await db.ExecuteScalarAsync<int>(
                    "SELECT PaymentStatus::int FROM dbo.ShopOrder WHERE ShopOrderKey=@key", new { key }) == 2);
            }

            async Task VerifyReceivedReturnAsync()
            {
                var returnBuyer = Guid.NewGuid();
                var originalOrder = Guid.NewGuid();
                var returnCart = await ReadAsync(HttpMethod.Put, commerce + "/cart", returnBuyer,
                    new { productId = 0, bundleId, quantity = 3, expectedRevision = 0 });
                returnCart = await ReadAsync(HttpMethod.Put, commerce + "/cart/coupon", returnBuyer,
                    new { code = "BOX10", expectedRevision = returnCart.GetProperty("revision").GetInt64() });
                Assert.AreEqual(net, returnCart.GetProperty("total").GetDecimal());
                await PayAsync(await ReadAsync(HttpMethod.Post, commerce + "/checkout", returnBuyer, new
                {
                    requestId = originalOrder, revision = returnCart.GetProperty("revision").GetInt64(), expectedTotal = net,
                    expectedQuote = returnCart.GetProperty("quote").GetString(), checkout.shipping
                }), originalOrder);
                var originalLine = await db.QuerySingleAsync<PaperOrderLine>("""
                    SELECT o.Id AS OrderId,i.Id AS LineId FROM dbo.ShopOrder o JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id WHERE o.ShopOrderKey=@originalOrder
                    """, new { originalOrder });
                var orderPath = $"{root}/api/shop/orders/{originalLine.OrderId}";
                var firstDelivery = await ReadAsync(HttpMethod.Post, orderPath + "/deliveries", Owner,
                    new { warehouseId, lines = new[] { new { orderItemId = originalLine.LineId, quantity = 1 } } }, "wholesale-first-box");
                Assert.AreEqual(1, firstDelivery.GetProperty("deliveryStatus").GetInt32());
                var shipped = await ReadAsync(HttpMethod.Post, orderPath + "/deliveries", Owner,
                    new { warehouseId, lines = new[] { new { orderItemId = originalLine.LineId, quantity = 2 } } }, "wholesale-other-boxes");
                Assert.AreEqual(2, shipped.GetProperty("deliveryStatus").GetInt32());
                var shippedLine = shipped.GetProperty("items")[0].GetProperty("id").GetInt64();
                var disputePath = $"{commerce}/orders/{originalOrder}/dispute";
                var openedReturn = await ReadAsync(HttpMethod.Post, disputePath, returnBuyer, new { reason = "已收货纸箱一箱规格不符" });
                await ReadAsync(HttpMethod.Post, disputePath + "/evidence", returnBuyer,
                    new { requestId = Guid.NewGuid(), statement = "已交付三箱，核对后退回一整箱" });
                await ReadAsync(HttpMethod.Post, $"{root}/api/order-disputes/{originalOrder}/evidence", Owner,
                    new { requestId = Guid.NewGuid(), statement = "已收到退回的纸箱一箱十件" });
                var received = await ReadAsync(HttpMethod.Post, orderPath + "/returns", Owner,
                    new { reason = "实收退货", lines = new[] { new { deliveryItemId = shippedLine, quantity = 1 } } }, "wholesale-receive-one-box");
                var returnKey = received.GetProperty("returnKey").GetGuid();
                Assert.AreEqual(new StockBalance(7 * unitsPerPackage, 0, 7 * unitsPerPackage, 21 * unitsPerPackage), await StockAsync(db, productId));
                var reviewer = $"{root}/api/order-dispute-review/{originalOrder}";
                await ExpectAsync(HttpMethod.Post, reviewer + "/return/quote", Admin, HttpStatusCode.Conflict, new { returnKey = Guid.NewGuid() });
                var returnQuote = await ReadAsync(HttpMethod.Post, reviewer + "/return/quote", Admin, new { returnKey });
                var expectedReturn = Money(net * 2 / 3) - Money(net / 3);
                Assert.AreEqual(expectedReturn, returnQuote.GetProperty("amount").GetDecimal());
                await ExpectAsync(HttpMethod.Post, reviewer + "/return", Admin, HttpStatusCode.Conflict,
                    new { returnKey, reason = "确认已实际收到退货", expectedAmount = expectedReturn + 0.01m });
                var accepted = new { returnKey, reason = "确认已实际收到退货", expectedAmount = expectedReturn };
                var refund = await ReadAsync(HttpMethod.Post, reviewer + "/return", Admin, accepted);
                var receiptKey = refund.GetProperty("refundKey").GetGuid();
                await WaitAsync(async () => await db.ExecuteScalarAsync<int>(
                    "SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@receiptKey", new { receiptKey }) == 1);
                var duplicate = await ReadAsync(HttpMethod.Post, reviewer + "/return", Admin, accepted);
                Assert.AreEqual(receiptKey, duplicate.GetProperty("refundKey").GetGuid());
                var closed = await ReadAsync(HttpMethod.Post, reviewer + "/refund", Admin, new { refundKey = receiptKey });
                Assert.AreEqual("closed", closed.GetProperty("state").GetString());
                var money = await db.QuerySingleAsync<ReceivedReturnLedger>("""
                    SELECT o.ConfirmedPaidAmount AS Paid,r.Amount,r.ReceivableAmount,r.PrepaidAmount,o.PrepaidAmount AS PrepaidRemaining,
                        s.ReturnKey,r.FundTransactionId,l.Id AS InventoryLedgerId,l.Quantity
                    FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId JOIN dbo.SalesReturn s ON s.Id=r.SalesReturnId
                    JOIN dbo.InventoryLedger l ON l.SourceId=s.ReturnKey WHERE r.RefundKey=@receiptKey
                    """, new { receiptKey });
                Assert.AreEqual(net, money.Paid);
                Assert.AreEqual(expectedReturn, money.Amount);
                Assert.AreEqual(expectedReturn, money.ReceivableAmount);
                Assert.AreEqual(0m, money.PrepaidAmount);
                Assert.AreEqual(0m, money.PrepaidRemaining);
                Assert.AreEqual(returnKey, money.ReturnKey);
                Assert.AreEqual((decimal)unitsPerPackage, money.Quantity);
                Assert.AreEqual(new StockBalance(7 * unitsPerPackage, 0, 7 * unitsPerPackage, 21 * unitsPerPackage), await StockAsync(db, productId));
                TestContext.WriteLine($"WHOLESALE_RETURN\tG04\t{originalOrder}\t{firstDelivery.GetProperty("deliveryKey").GetGuid()}\t{shipped.GetProperty("deliveryKey").GetGuid()}\t{openedReturn.GetProperty("id").GetGuid()}\t{returnKey}\t{receiptKey}\t{net:F2}\t{expectedReturn:F2}\t{money.InventoryLedgerId}\t{money.FundTransactionId}\t{money.Quantity}");
            }

            async Task<JsonElement> ReadAsync(HttpMethod method, string path, Guid actor, object? value = null, string? key = null)
            {
                using var response = await SendAsync(api, method, path, actor, value, key);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
                return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            }

            async Task ExpectAsync(HttpMethod method, string path, Guid actor, HttpStatusCode expected, object value, string? key = null)
            {
                using var response = await SendAsync(api, method, path, actor, value, key);
                Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync(Ct);
            Console.WriteLine(await stdout);
            Console.WriteLine(await stderr);
        }

        async Task WaitAsync(Func<Task<bool>> expected)
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!await expected())
            {
                Assert.IsTrue(DateTime.UtcNow < until, "Timed out waiting for the payment or refund callback.");
                await Task.Delay(100, Ct);
            }
        }
    },reuseConnections:inspectionBrowser || scenario is "S08" or "S09" or "S10" or "G08" or "G09" or "G10" or "G11" or "S15" or "S16" or "S17" or "S18" or "S19" or "S20" or "S21" or "S22" or "S23" or "S24" or "S26" or "S27" or "S29" or "S30" or "S31" or "S32");

    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static Uri FreeLoopbackUri()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
    }

    private sealed record PaperOrderLine(long OrderId, long LineId);
    private sealed record PaperRefundLedger(decimal Amount, decimal ReceivableAmount, decimal PrepaidAmount, decimal PrepaidRemaining,
        int DeliveryStatus, decimal Quantity, decimal RestoredCost, long InventoryLedgerId, long FundTransactionId, int Returns);
    private sealed record ReceivedReturnLedger(decimal Paid, decimal Amount, decimal ReceivableAmount, decimal PrepaidAmount,
        decimal PrepaidRemaining, Guid ReturnKey, long FundTransactionId, long InventoryLedgerId, decimal Quantity);
}
