using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.StoreCommerce;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task RiceMealG09LocksTheBundleAndRefundsASeparatelyPricedMissingSide() => VerifyTradeAsync("G09", 1);

    private async Task VerifyRiceMealOrdersAsync(HttpClient api,NpgsqlConnection db,long warehouseId,Uri gateway,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root = "/api/hosted-shops/1";
        const string commerce = root + "/commerce";
        const string listing = root + "/api/listing-templates";
        const decimal mealPrice = 30m;
        const decimal sidePrice = 4m;
        var buyer = Guid.NewGuid();
        var secondBuyer = Guid.NewGuid();
        string[] names = ["卤鸡 150 克", "米饭 200 克", "青菜 80 克"];
        var template = (await Read(HttpMethod.Get,listing,Owner))
            .Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Single(t => t.Code == "G09");
        var draftKey = Guid.NewGuid();
        var fields = template.Fields.Where(field => field.Required).ToDictionary(field => field.Key,Sample);
        fields["price"] = "30.00";
        fields["meal_contents"] = string.Join("、",names);
        var draft = await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey:D}",Owner,
            new SaveListingEditDraft("G09",template.Version,"卤鸡饭套餐",fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength());
        Assert.AreEqual(fields["meal_contents"],draft.GetProperty("fields").GetProperty("meal_contents").GetString());

        var productIds = new int[names.Length];
        decimal[] prices = [22m,4m,sidePrice];
        for (var index = 0; index < names.Length; index++)
        {
            productIds[index] = await CreateStockedDraftAsync(api,names[index],prices[index],warehouseId,8);
            await PublishPhysicalDraftAsync(api,"G09",productIds[index],buyer,prices[index]);
        }

        var bundle = new { id = 0, name = "卤鸡饭套餐", totalPrice = mealPrice,
            lines = productIds.Select(productId => new { productId, quantity = 1 }).ToArray() };
        var bundleId = (await Read(HttpMethod.Post,root+"/api/bundles",Owner,bundle)).GetProperty("id").GetInt64();
        var cart = await Read(HttpMethod.Put,commerce+"/cart",buyer,new { productId = 0,bundleId,quantity = 1,expectedRevision = 0 });
        Assert.AreEqual(mealPrice,cart.GetProperty("total").GetDecimal());
        var packedOrderKey = Guid.NewGuid();
        await Expect(HttpMethod.Post,commerce+"/checkout",buyer,HttpStatusCode.Conflict,Checkout(cart,packedOrderKey,29m));
        var orderedMeal = await Read(HttpMethod.Post,commerce+"/checkout",buyer,Checkout(cart,packedOrderKey));
        AssertBundle(orderedMeal);
        await pay(orderedMeal,packedOrderKey);

        await Read(HttpMethod.Put,$"{root}/api/bundles/{bundleId}",Owner,bundle with { totalPrice = 32m,lines = bundle.lines[..2] });
        var history = await Read(HttpMethod.Get,commerce+"/orders",buyer);
        AssertBundle(history.EnumerateArray().Single(order => order.GetProperty("requestId").GetGuid() == packedOrderKey));
        var packedLines = await Lines(packedOrderKey);
        Assert.HasCount(1,packedLines,"整套在订单中只有一条可验收和退款的明细。");
        var packed = packedLines.Single();
        var packedPath = OrderPath(packed.OrderId);
        var fulfilled = await Read(HttpMethod.Post,packedPath+"/deliveries",Owner,Delivery([packed]),"g09-bundle-deliver");
        Assert.AreEqual(2,fulfilled.GetProperty("deliveryStatus").GetInt32());
        await Read(HttpMethod.Post,packedPath+"/complete",Owner,key:"g09-bundle-complete");
        var packedPayment = await Payment(packed.OrderId);
        await VerifyGatewayRefundAsync(gateway,packedPayment,packedOrderKey,0m);
        TestContext.WriteLine($"MEAL_BUNDLE\t{draftKey:D}\t{bundleId}\t{packedOrderKey:D}\t{packedPayment:D}\t{fulfilled.GetProperty("deliveryKey").GetGuid():D}");

        // Keep each agreed price as a separate order line so only the missing side can be refunded.
        long revision = 0;
        JsonElement splitCart = default;
        foreach (var productId in productIds)
        {
            splitCart = await Read(HttpMethod.Put,commerce+"/cart",secondBuyer,new { productId,quantity = 1,expectedRevision = revision });
            revision = splitCart.GetProperty("revision").GetInt64();
        }
        var splitOrderKey = Guid.NewGuid();
        var splitOrder = await Read(HttpMethod.Post,commerce+"/checkout",secondBuyer,Checkout(splitCart,splitOrderKey));
        Assert.AreEqual(mealPrice,splitOrder.GetProperty("total").GetDecimal());
        await pay(splitOrder,splitOrderKey);
        var split = await Lines(splitOrderKey);
        Assert.HasCount(3,split);
        var side = split.Single(line => line.ProductId == productIds[2]);
        Assert.AreEqual(sidePrice,side.Paid);
        var sale = OrderPath(side.OrderId);
        var proposal = new { specification = "土豆 80 克",reason = "测试青菜缺货时更换配菜" };
        await Expect(HttpMethod.Post,$"{root}/api/local-products/orders/{splitOrderKey:D}/items/{side.ItemId}/consent",
            Owner,HttpStatusCode.Conflict,proposal);
        await Expect(HttpMethod.Post,sale+"/deliveries",Owner,HttpStatusCode.Conflict,
            new { warehouseId,lines = new[] { new { orderItemId = side.ItemId,quantity = 1,specification = proposal.specification } } },
            "g09-unsupported-side-change");
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM dbo.SalesDelivery WHERE ShopOrderId=@OrderId
            """,new { side.OrderId }));
        var handover = await Read(HttpMethod.Post,sale+"/deliveries",Owner,Delivery(split.Where(line => line != side)),"g09-deliver-main-rice");
        Assert.AreEqual(1,handover.GetProperty("deliveryStatus").GetInt32());
        var disputePath = $"{commerce}/orders/{splitOrderKey:D}/dispute";
        var dispute = await Read(HttpMethod.Post,disputePath,secondBuyer,new { reason = "收到卤鸡和米饭，少一份青菜" });
        await Read(HttpMethod.Post,disputePath+"/evidence",secondBuyer,new { requestId = Guid.NewGuid(),statement = "交接只确认主菜和米饭" });
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{splitOrderKey:D}/evidence",Owner,
            new { requestId = Guid.NewGuid(),statement = "核对交接，无替换记录，青菜未交付" });
        var review = $"{root}/api/order-dispute-review/{splitOrderKey:D}";
        var refundLines = new[] { new { orderItemId = side.ItemId,quantity = 1 } };
        await Expect(HttpMethod.Post,review+"/undelivered/quote",Admin,HttpStatusCode.Conflict,
            new { lines = new[] { new { orderItemId = split.Single(line => line.ProductId == productIds[0]).ItemId,quantity = 1 } } });
        var quote = await Read(HttpMethod.Post,review+"/undelivered/quote",Admin,new { lines = refundLines });
        Assert.AreEqual(sidePrice,quote.GetProperty("amount").GetDecimal());
        var approval = new { reason = "按青菜独立成交明细退款",expectedAmount = sidePrice,lines = refundLines };
        var approved = await Read(HttpMethod.Post,review+"/undelivered",Admin,approval);
        var refund = approved.GetProperty("refundKey").GetGuid();
        await wait(async () => await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refund",new { refund }) == 1);
        Assert.AreEqual(refund,(await Read(HttpMethod.Post,review+"/undelivered",Admin,approval)).GetProperty("refundKey").GetGuid());
        var closed = await Read(HttpMethod.Post,review+"/refund",Admin,new { refundKey = refund });
        Assert.AreEqual("closed",closed.GetProperty("state").GetString());
        await Read(HttpMethod.Post,sale+"/complete",Owner,key:"g09-split-complete");
        var splitPayment = await Payment(side.OrderId);
        await VerifyGatewayRefundAsync(gateway,splitPayment,splitOrderKey,sidePrice);
        Assert.AreEqual(26m,await db.ExecuteScalarAsync<decimal>("""
            SELECT ConfirmedPaidAmount-RefundedAmount FROM dbo.ShopOrder WHERE Id=@OrderId
            """,new { side.OrderId }));
        TestContext.WriteLine($"MEAL_SPLIT\t{splitOrderKey:D}\t{splitPayment:D}\t{handover.GetProperty("deliveryKey").GetGuid():D}\t{dispute.GetProperty("id").GetGuid():D}\t{refund:D}\t{side.ItemId}");

        void AssertBundle(JsonElement order)
        {
            Assert.AreEqual(mealPrice,order.GetProperty("total").GetDecimal());
            var parts = order.GetProperty("items").EnumerateArray().Single().GetProperty("components").EnumerateArray().ToArray();
            CollectionAssert.AreEquivalent(names,parts.Select(part => part.GetProperty("name").GetString()).ToArray());
            Assert.IsTrue(parts.All(part => part.GetProperty("quantity").GetInt32() == 1));
        }

        static string OrderPath(long id) => $"/api/hosted-shops/1/api/shop/orders/{id}";
        object Delivery(IEnumerable<MealLine> lines) => new { warehouseId,lines = lines.Select(line => new { orderItemId = line.ItemId,quantity = 1 }).ToArray() };
        static object Checkout(JsonElement cart,Guid key,decimal amount = mealPrice) => new
        {
            requestId = key,revision = cart.GetProperty("revision").GetInt64(),expectedTotal = amount,
            expectedQuote = cart.GetProperty("quote").GetString(),
            shipping = new { recipient = "隔离客户",phone = "10000000000",address = "隔离交付地址" }
        };
        async Task<MealLine[]> Lines(Guid key) => (await db.QueryAsync<MealLine>("""
            SELECT o.Id AS OrderId,i.Id AS ItemId,i.ProductId::int,i.NetPaidAllocation AS Paid
            FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId WHERE o.ShopOrderKey=@key
            """,new { key })).ToArray();
        Task<Guid> Payment(long orderId) => db.QuerySingleAsync<Guid>(
            "SELECT PaymentKey FROM dbo.OnlineStockPayment WHERE ShopOrderId=@orderId AND Status='Applied'",new { orderId });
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

    private sealed record MealLine(long OrderId,long ItemId,int? ProductId,decimal Paid);
}
