using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private async Task VerifyCourierOrderAsync(HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,Random random,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root = "/api/hosted-shops/1";
        var buyer=Guid.NewGuid();
        var rider=Guid.NewGuid();
        var other=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@rider,'Viewer')",new{rider});
        var offer=new
        {
            offerId=Guid.NewGuid(),name="同城代送文件",pickupAddress=$"验收区 A 点 {random.Next(1,31)} 号",
            dropoffAddress=$"验收区 B 点 {random.Next(1,31)} 号",routeMeters=random.Next(1000,4001),maxMeters=5000,price=30m
        };
        var seller=root+"/api/couriers";
        var outlet=$"{root}/commerce/couriers/{offer.offerId}";
        settings["LocalCommerce:CourierEnabled"]="false";
        await Expect(HttpMethod.Post,seller,Owner,HttpStatusCode.NotFound,offer);
        settings["LocalCommerce:CourierEnabled"]="true";
        await Expect(HttpMethod.Post,seller,buyer,HttpStatusCode.Forbidden,offer);
        await Expect(HttpMethod.Post,seller,Owner,HttpStatusCode.BadRequest,offer with {routeMeters=5001});
        await Read(HttpMethod.Post,seller,Owner,offer);
        Assert.AreEqual(offer.price,(await Read(HttpMethod.Get,outlet,buyer)).GetProperty("price").GetDecimal());
        var input=new{requestId=Guid.NewGuid(),offer.pickupAddress,offer.dropoffAddress,parcelNote="密封文件袋",expectedTotal=offer.price};
        await Expect(HttpMethod.Post,outlet+"/checkout",buyer,HttpStatusCode.Conflict,input with {dropoffAddress="路线外 C 点"});
        await Expect(HttpMethod.Post,outlet+"/checkout",buyer,HttpStatusCode.Conflict,input with {expectedTotal=29.99m});

        var successful=await Start(input.requestId);
        var signed=await Read(HttpMethod.Post,successful.Work,rider,
            new {action="deliver",evidence="收件人当面出示签收码",code=successful.Code});
        Assert.AreEqual("Delivered",signed.GetProperty("state").GetString());
        await Expect(HttpMethod.Post,successful.Work,rider,HttpStatusCode.Conflict,
            new {action="deliver",evidence="重复提交签收",code=successful.Code});
        var delivered=await db.QuerySingleAsync<CourierTestLedger>("""
            SELECT o.OrderStatus::int AS Status,o.PrepaidAmount,a.Amount AS Revenue,
                (SELECT count(*)::int FROM dbo.InventoryReservation WHERE ShopOrderId=o.Id) AS Reservations,
                (SELECT count(*)::int FROM dbo.InventoryLedger l JOIN dbo.SalesDelivery d ON d.DeliveryKey=l.SourceId
                    WHERE d.ShopOrderId=o.Id) AS StockEntries
            FROM dbo.ShopOrder o JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id WHERE o.ShopOrderKey=@key
            """,new{key=successful.Key});
        Assert.AreEqual(new CourierTestLedger(6,0m,30m,0,0),delivered);
        TestContext.WriteLine($"COURIER_DELIVERED\t{offer.offerId}\t{successful.Key}\t{successful.PickupProof}\t{signed.GetProperty("id").GetGuid()}\t{offer.routeMeters}\t30.00");

        var failed=await Start(Guid.NewGuid());
        var disputePath=$"{root}/commerce/orders/{failed.Key}/dispute";
        var review=$"{root}/api/order-dispute-review/{failed.Key}";
        var payout=$"{root}/api/courier-refunds/{failed.Key}";
        await Expect(HttpMethod.Post,failed.Detail+"/cancel-before-pickup",buyer,HttpStatusCode.Conflict,new{reason="实际已取件"});
        var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="门口照片不能证明收件人签收"});
        await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="收件人未收到文件"});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{failed.Key}/evidence",Owner,
            new{requestId=Guid.NewGuid(),statement="骑手找回文件袋，准备原路交还"});
        await Expect(HttpMethod.Post,failed.Work,rider,HttpStatusCode.Conflict,
            new{action="deliver",evidence="争议已立案，不能自行结单",code=failed.Code});
        var approval=new{reason="确认原件已交回",refundAmount=30m};
        await Expect(HttpMethod.Post,review+"/decision",Admin,HttpStatusCode.Conflict,approval);
        await Expect(HttpMethod.Post,payout,Admin,HttpStatusCode.Conflict);
        var returning=await Read(HttpMethod.Post,failed.Work,rider,new{action="begin-return",evidence="已找回原封文件袋"});
        await Expect(HttpMethod.Post,failed.Work,rider,HttpStatusCode.Conflict,
            new{action="return",evidence="签收码不可用于退件",code=failed.Code});
        var returnCode=(await Read(HttpMethod.Post,failed.Detail+"/code",buyer)).GetProperty("code").GetGuid();
        var returned=await Read(HttpMethod.Post,failed.Work,rider,new{action="return",evidence="发件人当面确认已收回原件",code=returnCode});
        await Expect(HttpMethod.Post,review+"/decision",Admin,HttpStatusCode.Conflict,approval with {refundAmount=29.99m});
        await Read(HttpMethod.Post,review+"/decision",Admin,approval);
        settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
        var refund=await Read(HttpMethod.Post,payout,Admin);
        var refundKey=refund.GetProperty("refundKey").GetGuid();
        await Expect(HttpMethod.Post,review+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
        settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
        await db.ExecuteAsync("UPDATE dbo.CourierServiceOrder SET NextRefundAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,payout,Admin)).GetProperty("refundKey").GetGuid());
        await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new{refundKey})==1);
        var closed=await Read(HttpMethod.Post,review+"/refund",Admin,new{refundKey});
        Assert.AreEqual("closed",closed.GetProperty("state").GetString());
        Assert.AreEqual("Refunded",(await Read(HttpMethod.Get,failed.Detail,buyer)).GetProperty("state").GetString());
        var ledger=await db.QuerySingleAsync<CourierReturnLedger>("""
            SELECT o.ConfirmedPaidAmount AS Paid,r.Amount,r.PrepaidAmount,o.PrepaidAmount AS Residual,r.ReceivableAmount,
                r.FundTransactionId,(SELECT count(*)::int FROM dbo.SalesDelivery WHERE ShopOrderId=o.Id) AS Deliveries,
                (SELECT count(*)::int FROM dbo.InventoryLedger WHERE SourceId=r.RefundKey) AS StockEntries
            FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE r.RefundKey=@refundKey
            """,new{refundKey});
        Assert.AreEqual(new CourierReturnLedger(30m,30m,30m,0m,0m,ledger.FundTransactionId,0,0),ledger);
        var canceledKey=Guid.NewGuid();
        var canceled=await Read(HttpMethod.Post,outlet+"/checkout",buyer,input with {requestId=canceledKey});
        await pay(canceled,canceledKey);
        var canceledDetail=$"{root}/commerce/courier-orders/{canceledKey}";
        var canceledReview=$"{root}/api/order-dispute-review/{canceledKey}";
        var cancellation=await Read(HttpMethod.Post,canceledDetail+"/cancel-before-pickup",buyer,new{reason="取件前取消"});
        Assert.AreEqual("CanceledBeforePickup",cancellation.GetProperty("state").GetString());
        await Expect(HttpMethod.Post,$"{seller}/orders/{canceledKey}/assign",Owner,HttpStatusCode.Conflict,new{rider});
        await Read(HttpMethod.Post,canceledReview+"/decision",Admin,new{reason="取件前全额退款",refundAmount=30m});
        var canceledRefund=(await Read(HttpMethod.Post,$"{root}/api/courier-refunds/{canceledKey}",Admin)).GetProperty("refundKey").GetGuid();
        await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@canceledRefund AND Amount=30",
            new{canceledRefund})==1);
        var canceledDispute=await Read(HttpMethod.Post,canceledReview+"/refund",Admin,new{refundKey=canceledRefund});
        Assert.AreEqual("closed",canceledDispute.GetProperty("state").GetString());
        TestContext.WriteLine($"COURIER_CANCELED\t{offer.offerId}\t{canceledKey}\t{cancellation.GetProperty("id").GetGuid()}\t{canceledDispute.GetProperty("id").GetGuid()}\t{canceledRefund}\t30.00\t30.00");
        await Expect(HttpMethod.Post,$"{seller}/{offer.offerId}/withdraw",Owner,HttpStatusCode.NoContent);
        await Expect(HttpMethod.Post,outlet+"/checkout",buyer,HttpStatusCode.Conflict,input with {requestId=Guid.NewGuid()});
        Assert.AreEqual("Refunded",(await Read(HttpMethod.Get,failed.Detail,buyer)).GetProperty("state").GetString());
        TestContext.WriteLine($"COURIER_RETURNED\t{offer.offerId}\t{failed.Key}\t{failed.PickupProof}\t{returning.GetProperty("id").GetGuid()}\t{returned.GetProperty("id").GetGuid()}\t{dispute.GetProperty("id").GetGuid()}\t{refundKey}\t{ledger.FundTransactionId}\t{offer.routeMeters}\t30.00\t30.00");

        async Task<(Guid Key,string Detail,string Work,Guid Code,Guid PickupProof)> Start(Guid key)
        {
            var checkout=input with {requestId=key};
            var order=await Read(HttpMethod.Post,outlet+"/checkout",buyer,checkout);
            Assert.AreEqual(30m,order.GetProperty("total").GetDecimal());
            Assert.IsFalse(order.GetProperty("statusText").GetString()!.Contains("库存",StringComparison.Ordinal));
            Assert.AreEqual(key,(await Read(HttpMethod.Post,outlet+"/checkout",buyer,checkout)).GetProperty("requestId").GetGuid());
            var detail=$"{root}/commerce/courier-orders/{key}";
            var work=detail+"/handover";
            var assign=$"{seller}/orders/{key}/assign";
            await Expect(HttpMethod.Get,detail,other,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,assign,Owner,HttpStatusCode.Conflict,new{rider});
            await pay(order,key);
            var original=await db.QuerySingleAsync<PaperOrderLine>("""
                SELECT o.Id AS OrderId,i.Id AS LineId FROM dbo.ShopOrder o JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id
                WHERE o.ShopOrderKey=@key
                """,new{key});
            var warehouseId=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
            await Expect(HttpMethod.Post,$"{root}/api/shop/orders/{original.OrderId}/deliveries",Owner,HttpStatusCode.Conflict,
                new {warehouseId,lines=new[]{new {orderItemId=original.LineId,quantity=1}}},$"courier-no-stock-{key:N}");
            await Expect(HttpMethod.Post,assign,Owner,HttpStatusCode.Forbidden,new{rider=other});
            await Read(HttpMethod.Post,assign,Owner,new{rider});
            await Expect(HttpMethod.Post,work,other,HttpStatusCode.Forbidden,new{action="pickup",evidence="无执行权限"});
            var pickup=await Read(HttpMethod.Post,work,rider,new{action="pickup",evidence="核对并取走密封文件袋"});
            await Expect(HttpMethod.Post,work,rider,HttpStatusCode.Conflict,new{action="deliver",evidence="只有门口照片"});
            await Expect(HttpMethod.Post,detail+"/code",rider,HttpStatusCode.NotFound);
            var code=(await Read(HttpMethod.Post,detail+"/code",buyer)).GetProperty("code").GetGuid();
            return (key,detail,work,code,pickup.GetProperty("id").GetGuid());
        }
        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? body=null,string? requestKey=null)
        {
            using var response=await SendAsync(api,method,path,actor,body,requestKey);
            Assert.AreEqual(status,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    private sealed record CourierTestLedger(int Status,decimal PrepaidAmount,decimal Revenue,int Reservations,int StockEntries);
    private sealed record CourierReturnLedger(decimal Paid,decimal Amount,decimal PrepaidAmount,decimal Residual,
        decimal ReceivableAmount,long FundTransactionId,int Deliveries,int StockEntries);
}
