using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private async Task RunTimedFulfillmentScreensAsync(HttpClient api, Dictionary<string, RepairBrowserActor> actors,
        string category, string platform, Guid order, string directory, object timed)
    {
        const string variable = "ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS";
        var previous = Environment.GetEnvironmentVariable(variable);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var fulfillment = new { code = category, normal = order, missing = order, photo = "", timed };
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable(variable, directory);
        try
        {
            if (platform == "web")
                await RunCommerceBrowserAsync(api, actors, "timed-fulfillment-live.cjs", new()
                {
                    ["SERVICE_FULFILLMENT_CASE"] = JsonSerializer.Serialize(fulfillment, options),
                    ["REPAIR_FIXTURE_API"] = api.BaseAddress!.AbsoluteUri
                }, listingWorkspace: true);
            else
            {
                var fixtureFile = Path.Combine(directory, "web-receipts.json");
                await File.WriteAllTextAsync(fixtureFile,
                    JsonSerializer.Serialize(new[] { new { code = category, fulfillment } }, options), Ct);
                try { await RunSampleNativeAsync(api, actors["merchant"].Token, actors["customer"].Token, platform); }
                finally { File.Delete(fixtureFile); }
            }
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    [TestMethod]
    public Task DelegationS20FulfillmentScreensUseAuthorizedFilesAndRefundUnperformedOrders() =>
        VerifyTradeAsync("S20", 0, fulfillmentUi: true);

    [TestMethod]
    public Task InspectionS23FulfillmentScreensUsePointPhotosAndRefundMissedPoints() =>
        VerifyTradeAsync("S23", 0, fulfillmentUi: true);

    private async Task VerifyFulfillmentScreensAsync(string category, HttpClient api, NpgsqlConnection db, Uri gateway,
        Dictionary<string, RepairBrowserActor> actors, IConfiguration settings, CleaningTestClock clock,
        Func<JsonElement, Guid, Task> pay, Func<Func<Task<bool>>, Task> wait)
    {
        const string root = "/api/hosted-shops/1";
        const string listing = root + "/api/listing-templates";
        const string quotePath = root + "/api/occasion/quotes";
        const string artifactVariable = "ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS";
        var directory = Environment.GetEnvironmentVariable(artifactVariable);
        Assert.IsFalse(string.IsNullOrWhiteSpace(directory));
        var delegation = category == "S20";
        var total = delegation ? 100m : 120m;
        var refundAmount = delegation ? 100m : 60m;
        var buyer = actors["customer"].Person;
        var outsider = actors["other"].Person;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var template = (await Read(HttpMethod.Get, listing, Owner)).Deserialize<ListingEditTemplate[]>(options)!
            .Single(item => item.Code == category);
        var fields = template.Fields.Where(field => field.Required).ToDictionary(field => field.Key, Sample);
        if (delegation)
        {
            fields["scope"] = "仅将模拟材料递交到本单窗口";
            fields["authorization"] = "仅代递并领取回执，禁止代签、改件或代付款。";
            fields["delivery"] = "递交并取得回执";
            fields["wait_minutes"] = "10";
            fields["base_fee"] = "100";
            fields["wait_fee"] = "2";
        }
        else
        {
            fields["scope"] = "分别核对入口灯箱、收银展示架";
            fields["schedule"] = "同日逐点完成";
            fields["points"] = "2";
            fields["point_fee"] = "60";
            fields["delivery"] = "每个点位提交照片和巡检报告，逐点验收";
        }
        var draftKey = Guid.NewGuid();
        var draft = await Read(HttpMethod.Put, $"{listing}/drafts/{draftKey:D}", Owner,
            new SaveListingEditDraft(category, template.Version, template.Example, fields, 0));
        Assert.AreEqual(0, draft.GetProperty("missingFields").GetArrayLength());
        settings["LocalCommerce:SampleServiceShopId"] = "1";
        settings[$"LocalCommerce:SampleServiceDrafts:{category}"] = draftKey.ToString("D");
        var photo = "";
        if (!delegation)
        {
            await using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("InspectionFixtures.A02.png")!;
            using var bytes = new MemoryStream();
            await resource.CopyToAsync(bytes, Ct);
            photo = Convert.ToBase64String(bytes.ToArray());
        }

        try
        {
            foreach (var platform in new[] { "web", "windows", "android" })
            {
                var start = clock.GetUtcNow().AddHours(1);
                var due = start.AddHours(4);
                var complete = await BookAsync(start, due);
                var missing = await BookAsync(start.AddHours(2), due);
                clock.Set(start.AddHours(3));
                var output = Path.Combine(directory!, platform);
                Directory.CreateDirectory(output);
                Environment.SetEnvironmentVariable(artifactVariable, output);
                var input = new { code = category, normal = complete.OrderKey, missing = missing.OrderKey, photo };
                if (platform == "web")
                    await RunCommerceBrowserAsync(api, actors, "service-fulfillment-live.cjs",
                        new() { ["SERVICE_FULFILLMENT_CASE"] = JsonSerializer.Serialize(input, options) }, listingWorkspace: true);
                else
                {
                    await File.WriteAllTextAsync(Path.Combine(output, "web-receipts.json"), JsonSerializer.Serialize(new[] {
                        new { code = category, fulfillment = input }
                    }, options), Ct);
                    await RunSampleNativeAsync(api, actors["merchant"].Token, actors["customer"].Token, platform);
                }

                var normalState = await ViewAsync(complete.OrderKey);
                Assert.AreEqual("Complete", normalState.State);
                Assert.IsTrue(normalState.Lines.All(line => line.Accepted && line.ProofKey.HasValue));
                Assert.AreEqual(total, normalState.Paid);
                await VerifyGatewayRefundAsync(gateway, complete.PaymentKey, complete.OrderKey, 0m);
                var missingState = await ViewAsync(missing.OrderKey);
                Assert.AreEqual("Open", missingState.State);
                var unfulfilled = missingState.Lines.Single(line => !line.Accepted);
                Assert.IsNull(unfulfilled.ProofKey);
                await Expect(HttpMethod.Get, $"commerce/occasion-orders/{missing.OrderKey:D}/fulfillment", outsider, HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get, $"commerce/occasion-orders/{missing.OrderKey:D}/lines/{unfulfilled.LineKey:D}/proof",
                    buyer, HttpStatusCode.NotFound);
                if (delegation)
                {
                    Assert.IsNotNull(normalState.MaterialKey);
                    Assert.IsNotNull(normalState.ReceiptKey);
                    Assert.IsNotNull(missingState.MaterialKey);
                    Assert.IsNull(missingState.ReceiptKey);
                    var raw = $"delegation-files/{missingState.MaterialKey:D}";
                    await Expect(HttpMethod.Get, $"commerce/occasion-orders/{missing.OrderKey:D}/{raw}", outsider, HttpStatusCode.NotFound);
                    await Expect(HttpMethod.Get, $"commerce/occasion-orders/{missing.OrderKey:D}/delegation-files/{normalState.MaterialKey:D}", buyer, HttpStatusCode.NotFound);
                    await Expect(HttpMethod.Get, $"api/occasion/orders/{complete.OrderKey:D}/delegation-files/{normalState.MaterialKey:D}", Owner, HttpStatusCode.NotFound);
                    await Expect(HttpMethod.Post, $"commerce/occasion-orders/{missing.OrderKey:D}/lines/{unfulfilled.LineKey:D}/proof",
                        Owner, HttpStatusCode.Conflict, new { proofKey = Guid.NewGuid(), unitsDelivered = 1, evidence = "缺回执的报告" });
                }
                else
                {
                    Assert.IsTrue(normalState.Lines.All(point => point.PhotoKey.HasValue));
                    Assert.IsNull(unfulfilled.PhotoKey);
                    var acceptedPoint = missingState.Lines.Single(point => point.Accepted);
                    await Expect(HttpMethod.Get, $"commerce/occasion-orders/{missing.OrderKey:D}/lines/{unfulfilled.LineKey:D}/inspection-photo/{acceptedPoint.PhotoKey:D}",
                        buyer, HttpStatusCode.NotFound);
                    await Expect(HttpMethod.Get, $"commerce/occasion-orders/{missing.OrderKey:D}/lines/{acceptedPoint.LineKey:D}/inspection-photo/{acceptedPoint.PhotoKey:D}",
                        outsider, HttpStatusCode.NotFound);
                }

                var disputePath = $"commerce/orders/{missing.OrderKey:D}/dispute";
                var dispute = await Read(HttpMethod.Post, $"{root}/{disputePath}", buyer, new { reason = delegation ? "未递交，缺受理回执" : "少完成一个点位" });
                clock.Set(due.AddSeconds(1));
                await Expect(HttpMethod.Post, $"commerce/occasion-orders/{missing.OrderKey:D}/settle", buyer, HttpStatusCode.Conflict);
                var held = await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@OrderKey", missing);
                Assert.AreEqual(refundAmount, held);
                await VerifyGatewayRefundAsync(gateway, missing.PaymentKey, missing.OrderKey, 0m);
                if (delegation)
                    await Expect(HttpMethod.Get, $"api/occasion-review/{missing.OrderKey:D}/delegation-files/{missingState.MaterialKey:D}",
                        Admin, HttpStatusCode.NotFound);
                var buyerEvidence = new { requestId = Guid.NewGuid(), statement = delegation ? "未收到受理回执。" : "核对后发现一个点位未巡检。" };
                var merchantEvidence = new { requestId = Guid.NewGuid(), statement = "核对本单凭据，确认该项未履约。" };
                await Read(HttpMethod.Post, $"{root}/{disputePath}/evidence", buyer, buyerEvidence);
                await Read(HttpMethod.Post, $"{root}/api/order-disputes/{missing.OrderKey:D}/evidence", Owner, merchantEvidence);
                var review = $"api/occasion-review/{missing.OrderKey:D}/resolve";
                var verdict = new { retain = missingState.Lines.Where(line => line.Accepted).Select(line => line.LineKey).ToArray(),
                    reason = "按本单已验收明细结算，未完成部分按原付款退款。" };
                await Expect(HttpMethod.Post, review, Owner, HttpStatusCode.Forbidden, verdict);
                await Expect(HttpMethod.Post, review, buyer, HttpStatusCode.Forbidden, verdict);
                await Expect(HttpMethod.Post, review, Admin, HttpStatusCode.Conflict, verdict with { retain = [..verdict.retain, unfulfilled.LineKey] });
                var resolutions = await Task.WhenAll(Read(HttpMethod.Post, $"{root}/{review}", Admin, verdict),
                    Read(HttpMethod.Post, $"{root}/{review}", Admin, verdict));
                var refundKey = resolutions[0].GetProperty("refundKey").GetGuid();
                foreach (var result in resolutions)
                {
                    Assert.AreEqual(refundKey, result.GetProperty("refundKey").GetGuid());
                    Assert.AreEqual(refundAmount, result.GetProperty("approvedRefund").GetDecimal());
                    Assert.AreEqual(total - refundAmount, result.GetProperty("recognizedAmount").GetDecimal());
                }
                await wait(async () => await db.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)", new { refundKey }));
                var retry = await Read(HttpMethod.Post, $"{root}/{review}", Admin, verdict);
                Assert.AreEqual(refundKey, retry.GetProperty("refundKey").GetGuid());
                var confirmPath = $"{root}/api/order-dispute-review/{missing.OrderKey:D}/refund";
                var confirm = await Read(HttpMethod.Post, confirmPath, Admin, new { refundKey });
                Assert.AreEqual("closed", confirm.GetProperty("state").GetString());
                Assert.AreEqual(refundKey, (await Read(HttpMethod.Post, confirmPath, Admin, new { refundKey })).GetProperty("refundKey").GetGuid());
                var refunds = (await db.QueryAsync<decimal>("""
                    SELECT r.Amount FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@OrderKey
                    """, missing)).ToArray();
                CollectionAssert.AreEqual(new[] { refundAmount }, refunds);
                await VerifyGatewayRefundAsync(gateway, missing.PaymentKey, missing.OrderKey, refundAmount);
                await File.WriteAllTextAsync(Path.Combine(output, "processing.json"), JsonSerializer.Serialize(new
                {
                    category, platform, complete, normalState, missing, missingState, dispute, held, buyerEvidence, merchantEvidence,
                    reviewer = Admin, refundKey, refundAmount, refundCount = refunds.Length, resolutions, retry, confirm
                }, options), Ct);
            }
        }
        finally { Environment.SetEnvironmentVariable(artifactVariable, directory); }

        async Task<FulfillmentTestOrder> BookAsync(DateTimeOffset startsAt, DateTimeOffset due)
        {
            var quoteKey = Guid.NewGuid();
            var lines = (delegation ? new[] { "模拟受理窗口" } : new[] { "A01 入口灯箱", "A02 收银展示架" })
                .Select((terms, index) => new
                {
                    lineKey = Guid.NewGuid(), kind = delegation ? "DelegationReceipt" : "InspectionPoint", terms, worker = Owner,
                    startsAt = startsAt.AddMinutes(index * 30), endsAt = startsAt.AddMinutes(index * 30 + 20), units = 1,
                    unitPrice = delegation ? 100m : 60m
                }).ToArray();
            await Read(HttpMethod.Post, quotePath, Owner, new
            {
                quoteKey, category, buyer, title = template.Example, location = "隔离验收点", dueAt = due, lines, draftKey,
                authorizationUntil = delegation ? due.AddHours(1) : (DateTimeOffset?)null
            });
            var quote = $"{root}/commerce/occasion-quotes/{quoteKey:D}";
            await Read(HttpMethod.Post, quote + "/approve", buyer, new { expectedTotal = total });
            var orderKey = Guid.NewGuid();
            await pay(await Read(HttpMethod.Post, quote + "/checkout", buyer, new { requestId = orderKey, expectedTotal = total }), orderKey);
            var paymentKey = await db.QuerySingleAsync<Guid>("""
                SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                """, new { orderKey });
            return new(orderKey, quoteKey, paymentKey, total);
        }

        async Task<ServiceFulfillmentOrder> ViewAsync(Guid order) =>
            (await Read(HttpMethod.Get, $"{root}/commerce/occasion-orders/{order:D}/fulfillment", buyer))
            .Deserialize<ServiceFulfillmentOrder>(options)!;

        async Task<JsonElement> Read(HttpMethod method, string path, Guid actor, object? input = null)
        {
            using var response = await SendAsync(api, method, path, actor, input);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method, string path, Guid actor, HttpStatusCode status, object? input = null)
        {
            using var response = await SendAsync(api, method, $"{root}/{path}", actor, input);
            Assert.AreEqual(status, response.StatusCode, $"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    private sealed record FulfillmentTestOrder(Guid OrderKey, Guid QuoteKey, Guid PaymentKey, decimal Total);
}
