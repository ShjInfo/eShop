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
    private async Task VerifyMovingOrdersAsync(HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,Random random,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        var buyer=Guid.NewGuid();
        var stranger=Guid.NewGuid();
        var quoteId=Guid.NewGuid();
        var orderKey=Guid.NewGuid();
        var changeOrderKey=Guid.NewGuid();
        var pieces=random.Next(4,13);
        var flights=random.Next(2,8);
        var meters=random.Next(500,20001);
        var pieceRate=RandomPrice(random,1200,4401);
        var flightRate=RandomPrice(random,125,695);
        var kilometerRate=RandomPrice(random,250,755);
        var extraPieces=random.Next(1,4);
        var actual=pieces-random.Next(1,pieces);
        var actualExtra=Environment.GetEnvironmentVariable("ESHOP_TEST_COMMERCE_SEED")=="92063" ? extraPieces-1 : extraPieces;
        var total=Money(pieces*(pieceRate+flights*flightRate)+meters*kilometerRate/1000);
        var expectedExtra=extraPieces*(pieceRate+flights*flightRate);
        var earned=Money(total*actual/pieces);
        var expectedRefund=total-earned;
        var extraEarned=Money(expectedExtra*actualExtra/extraPieces);
        var extraRefund=expectedExtra-extraEarned;
        var quote=new{quoteId,buyer,name="小型搬家",pickupAddress="隔离验收起点",dropoffAddress="隔离验收终点",
            pieces,flights,meters,pieceRate,flightRate,kilometerRate};
        var quotePath=$"{root}/commerce/moving-quotes/{quoteId}";
        var seller=$"{root}/api/moving/orders/{orderKey}";
        var customer=$"{root}/commerce/moving-orders/{orderKey}";
        var buyerCase=$"{root}/commerce/orders/{orderKey}/dispute";
        var adminCase=$"{root}/api/order-dispute-review/{orderKey}";
        var settlement=$"{root}/api/moving-refunds/{orderKey}";
        await Read(HttpMethod.Post,root+"/api/moving/quotes",Owner,quote);
        await Expect(HttpMethod.Get,quotePath,stranger,HttpStatusCode.NotFound);
        Assert.AreEqual(total,(await Read(HttpMethod.Get,quotePath,buyer)).GetProperty("amount").GetDecimal());
        var checkout=new{requestId=orderKey,expectedTotal=total};
        await Expect(HttpMethod.Post,quotePath+"/checkout",stranger,HttpStatusCode.NotFound,checkout);
        await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout with{expectedTotal=total+0.01m});
        var baseOrder=await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
        await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
        await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout with{requestId=Guid.NewGuid()});
        await Expect(HttpMethod.Post,seller+"/start",Owner,HttpStatusCode.Conflict);
        await pay(baseOrder,orderKey);
        await Expect(HttpMethod.Post,seller+"/start",buyer,HttpStatusCode.Forbidden);
        await Read(HttpMethod.Post,seller+"/start",Owner);

        const string reason="现场新增纸箱";
        var offered=await Read(HttpMethod.Post,seller+"/change",Owner,new{extraPieces,reason});
        var changeKey=offered.GetProperty("changeKey").GetGuid();
        var viewed=await Read(HttpMethod.Get,customer+"/change",buyer);
        Assert.AreEqual(expectedExtra,viewed.GetProperty("amount").GetDecimal());
        Assert.AreEqual(reason,viewed.GetProperty("reason").GetString());
        Assert.AreEqual(changeKey,viewed.GetProperty("changeKey").GetGuid());
        await Expect(HttpMethod.Get,customer+"/change",stranger,HttpStatusCode.NotFound);
        var report=new{pieces=actual,extraPieces=actualExtra,note=$"签收原报价 {actual} 件，新增 {actualExtra} 件"};
        var prematureReport=report with{extraPieces=extraPieces};
        await Expect(HttpMethod.Post,seller+"/report",Owner,HttpStatusCode.Conflict,prematureReport);
        var change=new{requestId=changeOrderKey,changeKey,expectedTotal=expectedExtra};
        await Expect(HttpMethod.Post,customer+"/change-checkout",Owner,HttpStatusCode.NotFound,change);
        await Expect(HttpMethod.Post,customer+"/change-checkout",buyer,HttpStatusCode.Conflict,change with{changeKey=Guid.NewGuid()});
        await Expect(HttpMethod.Post,customer+"/change-checkout",buyer,HttpStatusCode.Conflict,change with{expectedTotal=expectedExtra+0.01m});
        var addedOrder=await Read(HttpMethod.Post,customer+"/change-checkout",buyer,change);
        await Expect(HttpMethod.Post,seller+"/report",Owner,HttpStatusCode.Conflict,prematureReport);
        await pay(addedOrder,changeOrderKey);
        var reported=await Read(HttpMethod.Post,seller+"/report",Owner,report);
        var reportKey=reported.GetProperty("reportKey").GetGuid();
        Assert.AreEqual(reportKey,(await Read(HttpMethod.Get,customer+"/report",buyer)).GetProperty("reportKey").GetGuid());
        await Expect(HttpMethod.Post,$"{customer}/reports/{reportKey}/accept",buyer,HttpStatusCode.Conflict);
        await Expect(HttpMethod.Post,$"{root}/commerce/orders/{changeOrderKey}/dispute",buyer,HttpStatusCode.Conflict,
            new{reason="须在主单处理"});
        var opened=await Read(HttpMethod.Post,buyerCase,buyer,new{reason="原报价部分物品未送达"});
        await Read(HttpMethod.Post,buyerCase+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement=$"签收原报价 {actual} 件，现场加项 {actualExtra} 件"});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,
            new{requestId=Guid.NewGuid(),statement=$"核对签收单，确认原清单 {actual} 件和新增纸箱 {actualExtra} 件"});
        var verdict=new{acceptedPieces=actual,acceptedExtra=actualExtra,reason="分别按原合同和现场加项的签收件数结算"};
        await Expect(HttpMethod.Post,settlement,Admin,HttpStatusCode.Conflict,verdict with{acceptedPieces=actual+1});
        settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
        var adjusted=await Read(HttpMethod.Post,settlement,Admin,verdict);
        var refundKey=adjusted.GetProperty("refundKey").GetGuid();
        Assert.AreEqual(expectedRefund+extraRefund,adjusted.GetProperty("amount").GetDecimal());
        var parts=adjusted.GetProperty("refunds").EnumerateArray().ToArray();
        Guid? extraRefundKey=extraRefund>0
            ? parts.Single(p=>p.GetProperty("orderKey").GetGuid()==changeOrderKey).GetProperty("refundKey").GetGuid()
            : null;
        Assert.HasCount(extraRefundKey.HasValue?2:1,parts);
        var itemId=await db.ExecuteScalarAsync<long>("""
            SELECT i.Id FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId WHERE o.ShopOrderKey=@orderKey
            """,new{orderKey});
        var physicalLines=new[]{new{orderItemId=itemId,quantity=pieces-actual}};
        if(!extraRefundKey.HasValue)
        {
            await Expect(HttpMethod.Post,adminCase+"/undelivered/quote",Admin,HttpStatusCode.Conflict,new{lines=physicalLines});
            await Expect(HttpMethod.Post,adminCase+"/undelivered",Admin,HttpStatusCode.Conflict,
                new{verdict.reason,expectedAmount=expectedRefund,lines=physicalLines});
        }
        await Expect(HttpMethod.Post,adminCase+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
        settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
        await db.ExecuteAsync("""
            UPDATE dbo.MovingRefund SET NextAttempt=CASE WHEN RefundKey=@refundKey THEN clock_timestamp()
                ELSE clock_timestamp()+interval '5 minutes' END WHERE RefundKey IN (@refundKey,@extraRefundKey)
            """,new{refundKey,extraRefundKey});
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,settlement,Admin,verdict)).GetProperty("refundKey").GetGuid());
        await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new{refundKey})==1);
        if(extraRefundKey.HasValue)
        {
            await Expect(HttpMethod.Post,adminCase+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
            await db.ExecuteAsync("UPDATE dbo.MovingRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@extraRefundKey",new{extraRefundKey});
            await Read(HttpMethod.Post,settlement,Admin,verdict);
            await wait(async()=>await db.ExecuteScalarAsync<int>(
                "SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@extraRefundKey",new{extraRefundKey})==1);
        }
        Assert.AreEqual("closed",(await Read(HttpMethod.Post,adminCase+"/refund",Admin,new{refundKey})).GetProperty("state").GetString());

        var rows=(await db.QueryAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
            WHERE o.ShopOrderKey IN (@orderKey,@changeOrderKey)
            """,new{orderKey,changeOrderKey})).ToArray();
        Assert.HasCount(2,rows);
        var main=rows.Single(r=>r.OrderKey==orderKey);
        var extra=rows.Single(r=>r.OrderKey==changeOrderKey);
        Assert.AreEqual(total,main.Paid);
        Assert.AreEqual(earned,main.Earned);
        Assert.AreEqual(refundKey,main.RefundKey);
        Assert.AreEqual(expectedRefund,main.Amount);
        Assert.AreEqual(extraEarned,extra.Earned);
        Assert.AreEqual(expectedExtra,extra.Paid);
        Assert.AreEqual(extraRefundKey,extra.RefundKey);
        Assert.AreEqual(extraRefund,extra.Amount??0m);
        Assert.AreNotEqual(main.PaymentKey,extra.PaymentKey);
        Assert.AreEqual(0m,main.Residual+extra.Residual);
        await VerifyGatewayRefundAsync(gateway,main.PaymentKey,orderKey,expectedRefund);
        await VerifyGatewayRefundAsync(gateway,extra.PaymentKey,changeOrderKey,extraRefund);
        TestContext.WriteLine($"MOVING_PROOF\t{quoteId}\t{orderKey}\t{main.PaymentKey}\t{changeOrderKey}\t{extra.PaymentKey}\t{changeKey}\t{reportKey}\t{opened.GetProperty("id").GetGuid()}\t{refundKey}\t{main.FundTransactionId}\t{pieces}\t{flights}\t{meters}\t{pieceRate:F2}\t{flightRate:F2}\t{kilometerRate:F2}\t{actual}\t{extraPieces}\t{total:F2}\t{expectedExtra:F2}\t{earned:F2}\t{expectedRefund:F2}\t{actualExtra}\t{extraEarned:F2}\t{extraRefund:F2}\t{extraRefundKey}\t{extra.FundTransactionId}");

        var fullQuoteId=Guid.NewGuid();
        var fullOrderKey=Guid.NewGuid();
        var fullQuotePath=$"{root}/commerce/moving-quotes/{fullQuoteId}/checkout";
        await Read(HttpMethod.Post,root+"/api/moving/quotes",Owner,quote with{quoteId=fullQuoteId});
        await pay(await Read(HttpMethod.Post,fullQuotePath,buyer,checkout with{requestId=fullOrderKey}),fullOrderKey);
        var fullSeller=$"{root}/api/moving/orders/{fullOrderKey}";
        await Read(HttpMethod.Post,fullSeller+"/start",Owner);
        var fullReport=(await Read(HttpMethod.Post,fullSeller+"/report",Owner,
            new{pieces,extraPieces=0,note="原清单所有物品已送达"})).GetProperty("reportKey").GetGuid();
        var accepted=await Read(HttpMethod.Post,$"{root}/commerce/moving-orders/{fullOrderKey}/reports/{fullReport}/accept",buyer);
        Assert.AreEqual(pieces,accepted.GetProperty("acceptedPieces").GetInt32());
        var retained=await db.QuerySingleAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                a.Amount AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
            WHERE o.ShopOrderKey=@fullOrderKey AND o.OrderStatus=6 AND o.DeliveryStatus=2
            """,new{fullOrderKey});
        Assert.AreEqual(total,retained.Earned);
        Assert.AreEqual(0m,retained.Residual);
        Assert.IsNull(retained.RefundKey);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.InventoryReservation"));
        TestContext.WriteLine($"MOVING_COMPLETE\t{fullQuoteId}\t{fullOrderKey}\t{retained.PaymentKey}\t{fullReport}\t{pieces}\t{total:F2}");

        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }

        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode expected,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(expected,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    private sealed record ServiceTestPayment(Guid OrderKey,Guid PaymentKey,decimal Paid,decimal Residual,decimal Earned,
        Guid? RefundKey,decimal? Amount,long? FundTransactionId);
}
