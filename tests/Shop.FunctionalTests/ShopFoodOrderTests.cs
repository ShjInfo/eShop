using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task NoodlesG10PreservesPackingSelectionAndRefundsTheMissingBowl() => VerifyTradeAsync("G10",1);

    [TestMethod]
    public Task DumplingsG11PreservesPortionAndTemperatureAndRefundsTheMissingPortion() => VerifyTradeAsync("G11",1);

    private async Task VerifyFoodOrderAsync(string category,HttpClient api,NpgsqlConnection db,long warehouseId,Uri gateway,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root = "/api/hosted-shops/1";
        const string commerce = root + "/commerce";
        const string listing = root + "/api/listing-templates";
        var dumplings = category == "G11";
        var name = dumplings ? "猪肉白菜水饺（份）" : "红烧牛肉面（碗）";
        var price = dumplings ? 19.99m : 26m;
        var optionName = dumplings ? "出餐方式" : "汤底交付方式";
        var missingOption = dumplings ? "热食" : "汤面分装";
        var deliveredOption = dumplings ? "冷食" : "汤面同装";
        var buyer = Guid.NewGuid();
        var template = (await Read(HttpMethod.Get,listing,Owner))
            .Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Single(t => t.Code == category);
        var draftKey = Guid.NewGuid();
        var fields = template.Fields.Where(field => field.Required).ToDictionary(field => field.Key,Sample);
        var choiceField = dumplings ? "serving" : "broth";
        fields["price"] = price.ToString("F2",System.Globalization.CultureInfo.InvariantCulture);
        fields[dumplings ? "pieces_per_portion" : "bowl_contents"] = dumplings ? "12" : "面条 180 克、牛肉 60 克、汤 300 毫升";
        fields[choiceField] = missingOption;
        var draft = await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey:D}",Owner,
            new SaveListingEditDraft(category,template.Version,name,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength());
        Assert.AreEqual(missingOption,draft.GetProperty("fields").GetProperty(choiceField).GetString());

        var productId = await CreateStockedDraftAsync(api,name,price,warehouseId,8);
        var productPath = $"{PhysicalCatalogPath}/{productId}";
        var separate = new ShopVariantValue(Guid.NewGuid(),optionName,missingOption,0m,Required:true);
        var combined = new ShopVariantValue(Guid.NewGuid(),optionName,deliveredOption,0m,Required:true);
        var portion = dumplings ? new ShopVariantValue(Guid.NewGuid(),"每份件数","12 个",0m,Required:true) : null;
        await ConfigureProduct(separate);
        await PublishPhysicalDraftAsync(api,category,productId,buyer,price);
        await Expect(HttpMethod.Put,commerce+"/cart",buyer,HttpStatusCode.Conflict,Selection(0));
        await Expect(HttpMethod.Put,commerce+"/cart",buyer,HttpStatusCode.Conflict,Selection(0,separate.Id,combined.Id));
        var cart = await Read(HttpMethod.Put,commerce+"/cart",buyer,Selection(0,separate.Id));
        cart = await Read(HttpMethod.Put,commerce+"/cart",buyer,Selection(cart.GetProperty("revision").GetInt64(),combined.Id));
        Assert.AreEqual(price*2,cart.GetProperty("total").GetDecimal());

        var orderKey = Guid.NewGuid();
        var checkout = new { requestId = orderKey,revision = cart.GetProperty("revision").GetInt64(),
            expectedTotal = price*2,expectedQuote = cart.GetProperty("quote").GetString(),
            shipping = new { recipient = "隔离客户",phone = "10000000000",address = "测试配送点" } };
        await Expect(HttpMethod.Post,commerce+"/checkout",buyer,HttpStatusCode.Conflict,checkout with { expectedTotal = price });
        var order = await Read(HttpMethod.Post,commerce+"/checkout",buyer,checkout);
        AssertSnapshot(order);
        await pay(order,orderKey);

        // Changing today's menu must not alter the packing choice saved in the paid order.
        await ConfigureProduct(separate with { Value = $"新版{missingOption}" },published:true);
        var history = await Read(HttpMethod.Get,commerce+"/orders",buyer);
        AssertSnapshot(history.EnumerateArray().Single(row => row.GetProperty("requestId").GetGuid() == orderKey));
        var lines = (await db.QueryAsync<FoodOrderLine>("""
            SELECT o.Id AS OrderId,i.Id AS ItemId,i.AttributeSnapshotJson::text AS Attributes
            FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId WHERE o.ShopOrderKey=@orderKey
            """,new { orderKey })).ToArray();
        var deliveredLine = lines.Single(line => PackingOption(line) == combined.Id);
        var missingLine = lines.Single(line => PackingOption(line) == separate.Id);
        var sale = $"{root}/api/shop/orders/{deliveredLine.OrderId}";
        await Expect(HttpMethod.Post,sale+"/deliveries",Owner,HttpStatusCode.Conflict,Delivery(deliveredLine.ItemId,2),"g10-wrong-line-quantity");
        var handover = await Read(HttpMethod.Post,sale+"/deliveries",Owner,Delivery(deliveredLine.ItemId,1),"g10-deliver-combined");
        Assert.AreEqual(1,handover.GetProperty("deliveryStatus").GetInt32());

        var disputePath = $"{commerce}/orders/{orderKey:D}/dispute";
        var dispute = await Read(HttpMethod.Post,disputePath,buyer,new { reason = $"只收到{deliveredOption}订单明细，{missingOption}未送到" });
        await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new { requestId = Guid.NewGuid(),statement = $"交接只签收{deliveredOption}" });
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey:D}/evidence",Owner,
            new { requestId = Guid.NewGuid(),statement = $"核对交接单，{missingOption}明细未交付" });
        Assert.AreEqual(price,await db.QuerySingleAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE Id=@OrderId",new { missingLine.OrderId }));

        var review = $"{root}/api/order-dispute-review/{orderKey:D}";
        var refundLines = new[] { new { orderItemId = missingLine.ItemId,quantity = 1 } };
        if (dumplings)
            await Expect(HttpMethod.Post,review+"/undelivered/quote",Admin,HttpStatusCode.BadRequest,
                new { lines = new[] { new { orderItemId = missingLine.ItemId,quantity = 0.25m } } });
        await Expect(HttpMethod.Post,review+"/undelivered/quote",Admin,HttpStatusCode.Conflict,
            new { lines = new[] { new { orderItemId = deliveredLine.ItemId,quantity = 1 } } });
        var quote = await Read(HttpMethod.Post,review+"/undelivered/quote",Admin,new { lines = refundLines });
        Assert.AreEqual(price,quote.GetProperty("amount").GetDecimal());
        var approval = new { reason = $"未交付{missingOption}明细，按原成交价退款",expectedAmount = price,lines = refundLines };
        var approved = await Read(HttpMethod.Post,review+"/undelivered",Admin,approval);
        var refundKey = approved.GetProperty("refundKey").GetGuid();
        await wait(async () => await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new { refundKey }) == 1);
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review+"/undelivered",Admin,approval)).GetProperty("refundKey").GetGuid());
        Assert.AreEqual("closed",(await Read(HttpMethod.Post,review+"/refund",Admin,new { refundKey })).GetProperty("state").GetString());
        await Read(HttpMethod.Post,sale+"/complete",Owner,key:"g10-complete");
        var paymentKey = await db.QuerySingleAsync<Guid>(
            "SELECT PaymentKey FROM dbo.OnlineStockPayment WHERE ShopOrderId=@OrderId AND Status='Applied'",new { deliveredLine.OrderId });
        await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,price);
        TestContext.WriteLine($"FOOD_{category}\t{draftKey:D}\t{productId}\t{orderKey:D}\t{paymentKey:D}\t{handover.GetProperty("deliveryKey").GetGuid():D}\t{dispute.GetProperty("id").GetGuid():D}\t{refundKey:D}\t{missingLine.ItemId}");

        object Selection(long revision,params Guid[] options) => new { productId,quantity = 1,expectedRevision = revision,
            attributeValueIds = portion is null ? options : options.Append(portion.Id).ToArray() };
        object Delivery(long id,int quantity) => new { warehouseId,lines = new[] { new { orderItemId = id,quantity } } };
        Guid PackingOption(FoodOrderLine line)
        {
            using var attributes = JsonDocument.Parse(line.Attributes);
            return attributes.RootElement.EnumerateArray().Single(value => value.GetProperty("Attribute").GetString() == optionName).GetProperty("Id").GetGuid();
        }
        Task<JsonElement> ConfigureProduct(ShopVariantValue selected,bool published = false) => Read(HttpMethod.Put,productPath,Owner,
            new ShopCatalogItem { Name = name, Price = price, Published = published,
                Variants = new(portion is null ? [selected,combined] : [selected,combined,portion],[]) });
        void AssertSnapshot(JsonElement paid)
        {
            Assert.AreEqual(price*2,paid.GetProperty("total").GetDecimal());
            var entries = paid.GetProperty("items").EnumerateArray().ToArray();
            Assert.HasCount(2,entries);
            Assert.IsTrue(entries.All(line => line.GetProperty("quantity").GetInt32() == 1 && line.GetProperty("unitPrice").GetDecimal() == price));
            CollectionAssert.AreEquivalent(new[] { separate.Value,combined.Value },entries.Select(line =>
                line.GetProperty("attributes").EnumerateArray().Single(value => value.GetProperty("attribute").GetString() == optionName).GetProperty("value").GetString()).ToArray());
            if (portion is not null)
                Assert.IsTrue(entries.All(line => line.GetProperty("attributes").EnumerateArray().Any(value =>
                    value.GetProperty("id").GetGuid() == portion.Id && value.GetProperty("value").GetString() == portion.Value)));
        }
        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? input = null,string? key = null)
        {
            using var response = await SendAsync(api,method,path,actor,input,key);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object input,string? key = null)
        {
            using var response = await SendAsync(api,method,path,actor,input,key);
            Assert.AreEqual(status,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    private sealed record FoodOrderLine(long OrderId,long ItemId,string Attributes);
}
