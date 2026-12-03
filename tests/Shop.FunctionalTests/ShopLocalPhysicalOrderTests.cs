using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private async Task VerifyLocalPhysicalOrderAsync(string category,HttpClient api,NpgsqlConnection db,long productId,long warehouseId,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root = "/api/hosted-shops/1";
        const string cartPath = root + "/commerce/cart";
        const string checkoutPath = root + "/commerce/checkout";
        var buyer = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        var flower = category == "G05";
        var filter = category == "G06";
        var litter = category == "G07";
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var specification = flower ? "白玫瑰十二枝" : filter ? "滤网 FK-380" : "豆腐猫砂";
        var price = flower ? 89m : filter ? 49.90m : 18.60m;
        var quantity = litter ? 2 : 1;
        var name = flower ? "生日花束" : filter ? "空调滤网" : "豆腐猫砂 6 公斤";
        var total = price * quantity + (filter ? 70m : 0);
        var productPath = $"{root}/api/local-products/{productId}";
        await db.ExecuteAsync("UPDATE dbo.Product SET Name=@name,Price=@price WHERE Id=@productId",new {name,price,productId});
        if (litter)
            await Expect(HttpMethod.Put,productPath,Owner,HttpStatusCode.BadRequest,new {category,specification="活体动物",weightGrams=6000});
        var offer = await Read(HttpMethod.Put,productPath,Owner,new
        {
            category = filter ? "G06Part" : category, specification,
            weightGrams = litter ? (int?)6000 : null,
            availableDate = flower ? (DateOnly?)date : null,
            shippingPrefix = flower ? "测试市东区" : null
        });
        if (litter)
        {
            var (smallBag,_) = await SeedRealTimeProductAsync(db,4);
            await db.ExecuteAsync("UPDATE dbo.Product SET Name='豆腐猫砂 3 公斤',Price=11.40 WHERE Id=@smallBag",new {smallBag});
            await Read(HttpMethod.Put,$"{root}/api/local-products/{smallBag}",Owner,new {category,specification,weightGrams=3000});
            var other = await Read(HttpMethod.Put,cartPath,outsider,new {productId=smallBag,quantity=2,expectedRevision=0});
            Assert.AreEqual(22.80m,other.GetProperty("total").GetDecimal());
            Assert.AreEqual(3000,other.GetProperty("items")[0].GetProperty("localTerms").GetProperty("weightGrams").GetInt32());
        }
        long? installProduct = null;
        var cart = await Read(HttpMethod.Put,cartPath,buyer,new {productId,quantity,expectedRevision=0});
        Assert.AreEqual(price * quantity,cart.GetProperty("total").GetDecimal());
        if (filter)
        {
            installProduct = await db.ExecuteScalarAsync<long>("""
                INSERT INTO dbo.Product(Name,Price,TrackInventory,Published) VALUES('约定上门安装',70,false,true) RETURNING Id
                """);
            await Read(HttpMethod.Put,$"{root}/api/local-products/{installProduct}",Owner,
                new {category="G06Install",specification,partProductId=productId});
            cart = await Read(HttpMethod.Put,cartPath,buyer,new {productId=installProduct,quantity=1,
                expectedRevision=cart.GetProperty("revision").GetInt64()});
            var single = await Read(HttpMethod.Put,cartPath,outsider,new {productId=installProduct,quantity=1,expectedRevision=0});
            await Expect(HttpMethod.Post,checkoutPath,outsider,HttpStatusCode.Conflict,Checkout(single,70m,Guid.NewGuid(),null));
        }
        if (flower)
        {
            await Expect(HttpMethod.Post,checkoutPath,buyer,HttpStatusCode.Conflict,Checkout(cart,total,Guid.NewGuid(),date.AddDays(1)));
            await Expect(HttpMethod.Post,checkoutPath,buyer,HttpStatusCode.Conflict,Checkout(cart,total,Guid.NewGuid(),date,"测试市西区验收地址"));
        }
        var orderKey = Guid.NewGuid();
        var order = await Read(HttpMethod.Post,checkoutPath,buyer,Checkout(cart,total,orderKey,flower ? date : null));
        Assert.AreEqual(total,order.GetProperty("total").GetDecimal());
        var lines = order.GetProperty("items").EnumerateArray().ToArray();
        var item = lines.Single(line=>line.GetProperty("productId").GetInt64()==productId);
        var itemId = item.GetProperty("localOrderItemId").GetInt64();
        Assert.AreEqual(offer.GetProperty("revision").GetGuid(),item.GetProperty("localTerms").GetProperty("revision").GetGuid());
        Assert.AreEqual(price * quantity,item.GetProperty("total").GetDecimal());
        if (litter)
            Assert.AreEqual(12000,item.GetProperty("localTerms").GetProperty("weightGrams").GetInt32() * item.GetProperty("quantity").GetInt32());
        await pay(order,orderKey);
        var orderId = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new {orderKey});
        var sale = $"{root}/api/shop/orders/{orderId}";
        var orderDeliveries = sale + "/deliveries";
        var verifiedSpec = flower ? "粉玫瑰十二枝" : specification;
        Guid? consent = null;
        if (flower)
        {
            await Expect(HttpMethod.Post,orderDeliveries,Owner,HttpStatusCode.Conflict,Ship(itemId,1,verifiedSpec),"unconfirmed-flowers");
            var rejected = await Confirm(itemId,"红玫瑰十二枝",false);
            await Expect(HttpMethod.Post,orderDeliveries,Owner,HttpStatusCode.Conflict,Ship(itemId,1,"红玫瑰十二枝",consentId:rejected),"rejected-flowers");
            consent = await Confirm(itemId,verifiedSpec,true);
        }
        if (litter)
            await Expect(HttpMethod.Post,orderDeliveries,Owner,HttpStatusCode.Conflict,Ship(itemId,2,specification,3000),"wrong-weight");
        if (filter)
            await Expect(HttpMethod.Post,orderDeliveries,Owner,HttpStatusCode.Conflict,Ship(itemId,1,"滤网 FK-280"),"wrong-model");
        var delivered = await Read(HttpMethod.Post,orderDeliveries,Owner,
            Ship(itemId,quantity,verifiedSpec,litter ? 6000 : null,consent),"local-product-delivered");
        var deliveryId = delivered.GetProperty("items")[0].GetProperty("id").GetInt64();
        Guid? installDelivery = null;
        if (filter)
        {
            var installLine = lines.Single(line=>line.GetProperty("productId").GetInt64()==installProduct);
            Assert.AreEqual(70m,installLine.GetProperty("total").GetDecimal());
            var installId = installLine.GetProperty("localOrderItemId").GetInt64();
            await Expect(HttpMethod.Post,orderDeliveries,Owner,HttpStatusCode.Conflict,Ship(installId,1,"完工单 TEST-123"),"unconfirmed-install");
            consent = await Confirm(installId,"完工单 TEST-123",true);
            var work = await Read(HttpMethod.Post,orderDeliveries,Owner,Ship(installId,1,"完工单 TEST-123",consentId:consent),"completed-install");
            installDelivery = work.GetProperty("deliveryKey").GetGuid();
            Assert.AreEqual(2,work.GetProperty("deliveryStatus").GetInt32());
        }
        var disputePath = $"{root}/commerce/orders/{orderKey}/dispute";
        var reason = flower ? "花束已同意换色，实际到货花材有损伤" : filter ? "到货滤网与约定型号不符，安装人工已完成"
            : "其中一袋实收重量与成交规格不符";
        var dispute = await Read(HttpMethod.Post,disputePath,buyer,new {reason});
        await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new {requestId=Guid.NewGuid(),statement=reason});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,
            new {requestId=Guid.NewGuid(),statement="核对订单及实际退回明细，按原交易分摊退款"});
        await Expect(HttpMethod.Post,sale+"/returns",Owner,HttpStatusCode.Conflict,
            new {reason,lines=new[]{new {deliveryItemId=deliveryId,quantity=1}}},"return-without-disposition");
        var returned = await Read(HttpMethod.Post,sale+"/returns",Owner,
            new {reason,lines=new[]{new {deliveryItemId=deliveryId,quantity=1,quarantine=true}}},"returned-local-product");
        var returnKey = returned.GetProperty("returnKey").GetGuid();
        var review = $"{root}/api/order-dispute-review/{orderKey}";
        Assert.AreEqual(price,(await Read(HttpMethod.Post,review+"/return/quote",Admin,new {returnKey})).GetProperty("amount").GetDecimal());
        var approved = await Read(HttpMethod.Post,review+"/return",Admin,new {returnKey,expectedAmount=price,reason="已核对原退回明细"});
        var refundKey = approved.GetProperty("refundKey").GetGuid();
        await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new {refundKey})==1);
        var closed = await Read(HttpMethod.Post,review+"/refund",Admin,new {refundKey});
        Assert.AreEqual("closed",closed.GetProperty("state").GetString());
        Assert.AreEqual(10-quantity,await db.ExecuteScalarAsync<decimal>("""
            SELECT QuantityAvailable FROM dbo.InventoryBalance WHERE ProductId=@productId AND WarehouseId=@warehouseId
            """,new {productId,warehouseId}));
        Assert.AreEqual(1m,await db.ExecuteScalarAsync<decimal>("""
            SELECT b.QuantityOnHand FROM dbo.InventoryBalance b JOIN dbo.Warehouse w ON w.Id=b.WarehouseId
            WHERE b.ProductId=@productId AND w.Code='AFTERSALE_HOLD' AND NOT w.IsDefault
            """,new {productId}));
        var ledger = await db.QuerySingleAsync<LocalProof>("""
            SELECT o.ConfirmedPaidAmount AS Paid,r.Amount,r.FundTransactionId AS FundId,l.Id AS InventoryId,di.VerifiedSpecification,di.VerifiedWeightGrams
            FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId JOIN dbo.SalesReturn h ON h.Id=r.SalesReturnId
            JOIN dbo.InventoryLedger l ON l.SourceId=h.ReturnKey JOIN dbo.SalesDeliveryItem di ON di.Id=@deliveryId
            WHERE r.RefundKey=@refundKey
            """,new{refundKey,deliveryId});
        Assert.AreEqual(total,ledger.Paid);
        Assert.AreEqual(price,ledger.Amount);
        if (filter)
            Assert.AreEqual(70m,await db.ExecuteScalarAsync<decimal>("""
                SELECT ConfirmedPaidAmount-RefundedAmount FROM dbo.ShopOrder WHERE Id=@orderId
                """,new {orderId}));
        Assert.AreEqual(verifiedSpec,ledger.VerifiedSpecification);
        Assert.AreEqual(litter ? 6000 : null,ledger.VerifiedWeightGrams);
        TestContext.WriteLine($"LOCAL_PHYSICAL\t{category}\t{orderKey}\t{delivered.GetProperty("deliveryKey").GetGuid()}\t{installDelivery}\t{consent}\t{dispute.GetProperty("id").GetGuid()}\t{returnKey}\t{refundKey}\t{total:F2}\t{price:F2}\t{ledger.FundId}\t{ledger.InventoryId}");

        object Checkout(JsonElement priced,decimal amount,Guid key,DateOnly? day,string address="测试市东区验收地址")=>new
        {
            requestId=key,revision=priced.GetProperty("revision").GetInt64(),expectedTotal=amount,
            expectedQuote=priced.GetProperty("quote").GetString(),deliveryDate=day,
            shipping=new {recipient="隔离验收",phone="10000000000",address}
        };
        object Ship(long id,int count,string spec,int? grams=null,Guid? consentId=null)=>new
        {
            warehouseId,lines=new[]{new {orderItemId=id,quantity=count,specification=spec,weightGrams=grams,consentId}}
        };
        async Task<Guid> Confirm(long lineId,string spec,bool accepted)
        {
            var merchant = $"{root}/api/local-products/orders/{orderKey}/items/{lineId}/consent";
            var proposed = await Read(HttpMethod.Post,merchant,Owner,new {specification=spec,reason="隔离验收履约确认"});
            var id = proposed.GetProperty("id").GetGuid();
            var customer = $"{root}/commerce/orders/{orderKey}/items/{lineId}/consent";
            await Expect(HttpMethod.Post,$"{customer}/{id}",outsider,HttpStatusCode.NotFound,new {accepted=true});
            Assert.AreEqual(id,(await Read(HttpMethod.Get,customer,buyer)).GetProperty("id").GetGuid());
            Assert.AreEqual(accepted,(await Read(HttpMethod.Post,$"{customer}/{id}",buyer,new {accepted})).GetProperty("accepted").GetBoolean());
            return id;
        }
        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? body=null,string? key=null)
        {
            using var response=await SendAsync(api,method,path,actor,body,key);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? body=null,string? key=null)
        {
            using var response=await SendAsync(api,method,path,actor,body,key);
            Assert.AreEqual(status,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }
    private sealed record LocalProof(decimal Paid,decimal Amount,long FundId,long InventoryId,string VerifiedSpecification,int? VerifiedWeightGrams);
}
