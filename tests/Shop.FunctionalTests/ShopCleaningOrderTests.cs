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
    private async Task VerifyCleaningOrdersAsync(HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,
        Random random,CleaningTestClock clock,Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        const string seller=root+"/api/cleaning";
        var buyerA=Guid.NewGuid();
        var buyerB=Guid.NewGuid();
        var worker=Guid.NewGuid();
        var outsider=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@worker,'Viewer')",new{worker});
        var startsAt=DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().AddMinutes(random.Next(20,61)).ToUnixTimeSeconds());
        var offer=new{offerId=Guid.NewGuid(),name="两小时上门保洁",workScope="厨房、卫生间和客厅清洁",
            addressPrefix="验收市清洁区",worker,startsAt,price=RandomPrice(random,8500,16999),extraPrice=RandomPrice(random,2011,5909)};
        var address=offer.addressPrefix+$" {random.Next(10,81)} 号";
        var input=new{requestId=Guid.NewGuid(),address,expectedTotal=offer.price};
        settings["LocalCommerce:CleaningEnabled"]="false";
        await Expect(HttpMethod.Post,seller,Owner,HttpStatusCode.NotFound,offer);
        settings["LocalCommerce:CleaningEnabled"]="true";
        await Expect(HttpMethod.Post,seller,buyerA,HttpStatusCode.Forbidden,offer);
        await Read(HttpMethod.Post,seller,Owner,offer);
        var quote=await Read(HttpMethod.Get,$"{root}/commerce/cleaning/{offer.offerId}",buyerA);
        Assert.AreEqual(120,quote.GetProperty("packageMinutes").GetInt32());
        Assert.AreEqual(30,quote.GetProperty("extraMinutes").GetInt32());
        Assert.AreEqual(offer.price,quote.GetProperty("price").GetDecimal());
        Assert.AreEqual(offer.workScope,quote.GetProperty("workScope").GetString());
        var outlet=$"{root}/commerce/cleaning/{offer.offerId}/checkout";
        await Expect(HttpMethod.Post,outlet,buyerA,HttpStatusCode.Conflict,input with {expectedTotal=offer.price+0.01m});
        await Expect(HttpMethod.Post,outlet,buyerA,HttpStatusCode.Conflict,input with {address="配送范围外"});

        var competing=Guid.NewGuid();
        var submissions=await Task.WhenAll(
            SendAsync(api,HttpMethod.Post,outlet,buyerA,input),
            SendAsync(api,HttpMethod.Post,outlet,buyerB,input with {requestId=competing}));
        using var resultA=submissions[0];
        using var resultB=submissions[1];
        Assert.AreEqual(1,submissions.Count(r=>r.StatusCode==HttpStatusCode.OK),
            await resultA.Content.ReadAsStringAsync(Ct)+" / "+await resultB.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual(1,submissions.Count(r=>r.StatusCode==HttpStatusCode.Conflict));
        var winningIndex=resultA.IsSuccessStatusCode?0:1;
        var buyer=winningIndex==0?buyerA:buyerB;
        var orderKey=winningIndex==0?input.requestId:competing;
        var order=await submissions[winningIndex].Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.AreEqual(offer.price,order.GetProperty("total").GetDecimal());
        Assert.IsFalse(order.GetProperty("statusText").GetString()!.Contains("库存",StringComparison.Ordinal));
        var work=$"{root}/commerce/cleaning-orders/{orderKey}";
        await Expect(HttpMethod.Get,work,outsider,HttpStatusCode.NotFound);
        await Expect(HttpMethod.Post,work+"/start",worker,HttpStatusCode.Conflict);
        await pay(order,orderKey);
        await Expect(HttpMethod.Post,work+"/start",worker,HttpStatusCode.Conflict);

        var adjacent=offer with {offerId=Guid.NewGuid(),startsAt=startsAt.AddMinutes(120)};
        await Read(HttpMethod.Post,seller,Owner,adjacent);
        var adjacentOutlet=$"{root}/commerce/cleaning/{adjacent.offerId}/checkout";
        var held=(await Read(HttpMethod.Post,adjacentOutlet,outsider,input with {requestId=Guid.NewGuid()})).GetProperty("requestId").GetGuid();
        clock.Set(startsAt);
        await Expect(HttpMethod.Post,work+"/start",outsider,HttpStatusCode.Forbidden);
        await Read(HttpMethod.Post,work+"/start",worker);
        var extraInput=new{requestId=Guid.NewGuid(),extraKey=Guid.NewGuid(),expectedTotal=offer.extraPrice};
        await Expect(HttpMethod.Post,work+"/extra-checkout",buyer,HttpStatusCode.Conflict,extraInput);
        clock.Set(startsAt.AddMinutes(random.Next(72,101)));
        var extraKey=(await Read(HttpMethod.Post,work+"/extra-offer",worker)).GetProperty("extraKey").GetGuid();
        Assert.AreEqual(extraKey,(await Read(HttpMethod.Post,work+"/extra-offer",worker)).GetProperty("extraKey").GetGuid());
        var confirmedExtra=extraInput with {extraKey=extraKey};
        await Expect(HttpMethod.Post,work+"/extra-checkout",outsider,HttpStatusCode.NotFound,confirmedExtra);
        await Expect(HttpMethod.Post,work+"/extra-checkout",buyer,HttpStatusCode.Conflict,confirmedExtra with {expectedTotal=offer.extraPrice+0.01m});
        await Expect(HttpMethod.Post,work+"/extra-checkout",buyer,HttpStatusCode.Conflict,confirmedExtra);
        await Read(HttpMethod.Post,$"{root}/commerce/orders/{held}/cancel",outsider);
        var extraOrder=await Read(HttpMethod.Post,work+"/extra-checkout",buyer,confirmedExtra);
        Assert.AreEqual(offer.extraPrice,extraOrder.GetProperty("total").GetDecimal());
        Assert.AreEqual(confirmedExtra.requestId,(await Read(HttpMethod.Post,work+"/extra-checkout",buyer,confirmedExtra)).GetProperty("requestId").GetGuid());
        await Expect(HttpMethod.Post,adjacentOutlet,outsider,HttpStatusCode.Conflict,input with {requestId=Guid.NewGuid()});
        var reportInput=new{note="已完成成交清洁范围和经客户确认的加项"};
        clock.Set(startsAt.AddMinutes(125));
        await Expect(HttpMethod.Post,work+"/report",worker,HttpStatusCode.Conflict,reportInput);
        clock.Set(startsAt.AddMinutes(110));
        await pay(extraOrder,confirmedExtra.requestId);
        clock.Set(startsAt.AddMinutes(150));
        var report=await Read(HttpMethod.Post,work+"/report",worker,reportInput);
        var reportKey=report.GetProperty("reportKey").GetGuid();
        Assert.AreEqual(150,report.GetProperty("reportedMinutes").GetInt32());
        await Expect(HttpMethod.Post,$"{work}/reports/{reportKey}/accept",outsider,HttpStatusCode.NotFound);
        Assert.AreEqual(150,(await Read(HttpMethod.Post,$"{work}/reports/{reportKey}/accept",buyer)).GetProperty("acceptedMinutes").GetInt32());
        var earned=await db.QuerySingleAsync<CleaningEarned>("""
            SELECT count(*) FILTER (WHERE o.OrderStatus=6)::int AS Completed,
                sum(o.PrepaidAmount) AS Prepaid,sum(a.Amount) AS Revenue,
                (SELECT count(*)::int FROM dbo.InventoryReservation r JOIN dbo.ShopOrder x ON x.Id=r.ShopOrderId
                    WHERE x.ShopOrderKey IN (@orderKey,@extraOrderKey)) AS StockReservations
            FROM dbo.ShopOrder o JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            WHERE o.ShopOrderKey IN (@orderKey,@extraOrderKey)
            """,new{orderKey,extraOrderKey=confirmedExtra.requestId});
        Assert.AreEqual(new CleaningEarned(2,0m,offer.price+offer.extraPrice,0),earned);
        TestContext.WriteLine($"CLEANING_COMPLETE\t{offer.offerId}\t{orderKey}\t{extraKey}\t{confirmedExtra.requestId}\t{reportKey}\t{offer.price:F2}\t{offer.extraPrice:F2}\t150");

        var shortOffer=offer with {offerId=Guid.NewGuid(),startsAt=startsAt.AddMinutes(240),price=RandomPrice(random,7501,14991)};
        await Read(HttpMethod.Post,seller,Owner,shortOffer);
        var shortKey=Guid.NewGuid();
        var shortOrder=await Read(HttpMethod.Post,$"{root}/commerce/cleaning/{shortOffer.offerId}/checkout",buyer,
            input with {requestId=shortKey,expectedTotal=shortOffer.price});
        await pay(shortOrder,shortKey);
        var shortWork=$"{root}/commerce/cleaning-orders/{shortKey}";
        clock.Set(shortOffer.startsAt);
        await Read(HttpMethod.Post,shortWork+"/start",worker);
        var reported=random.Next(76,108);
        clock.Set(shortOffer.startsAt.AddMinutes(reported));
        var shortReport=await Read(HttpMethod.Post,shortWork+"/report",worker,new{note="仅完成部分成交清洁清单"});
        Assert.AreEqual(reported,shortReport.GetProperty("reportedMinutes").GetInt32());
        var shortReportKey=shortReport.GetProperty("reportKey").GetGuid();
        await Expect(HttpMethod.Post,$"{shortWork}/reports/{shortReportKey}/accept",buyer,HttpStatusCode.Conflict);
        var disputeUrl=$"{root}/commerce/orders/{shortKey}/dispute";
        var dispute=await Read(HttpMethod.Post,disputeUrl,buyer,new{reason="实际服务少于两小时"});
        var review=$"{root}/api/order-dispute-review/{shortKey}";
        var refundUrl=$"{root}/api/cleaning-refunds/{shortKey}";
        var acceptedMinutes=reported-random.Next(2,9);
        var decision=new{acceptedMinutes,reason="按现场记录及双方证据确认有效时长"};
        await Expect(HttpMethod.Post,refundUrl,Admin,HttpStatusCode.Conflict,decision);
        await Read(HttpMethod.Post,disputeUrl+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement=$"核对有效服务 {acceptedMinutes} 分钟"});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{shortKey}/evidence",Owner,
            new{requestId=Guid.NewGuid(),statement=$"同意按有效服务 {acceptedMinutes} 分钟结算"});
        await Expect(HttpMethod.Post,refundUrl,Admin,HttpStatusCode.Conflict,decision with {acceptedMinutes=reported+1});
        await Expect(HttpMethod.Post,review+"/decision",Admin,HttpStatusCode.Conflict,new{reason="绕开服务量",refundAmount=1});
        var earnings=Money(shortOffer.price*acceptedMinutes/120);
        var remainder=shortOffer.price-earnings;
        settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
        var approved=await Read(HttpMethod.Post,refundUrl,Admin,decision);
        Assert.AreEqual(remainder,approved.GetProperty("amount").GetDecimal());
        var refundKey=approved.GetProperty("refundKey").GetGuid();
        await Expect(HttpMethod.Post,review+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
        settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
        await db.ExecuteAsync("UPDATE dbo.CleaningRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,refundUrl,Admin,decision)).GetProperty("refundKey").GetGuid());
        await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new{refundKey})==1);
        Assert.AreEqual("closed",(await Read(HttpMethod.Post,review+"/refund",Admin,new{refundKey})).GetProperty("state").GetString());
        var ledger=await db.QuerySingleAsync<CleaningRefundLedger>("""
            SELECT o.ConfirmedPaidAmount AS Paid,r.Amount,r.PrepaidAmount,o.PrepaidAmount AS Residual,
                a.Amount AS Earned,r.FundTransactionId,o.OrderStatus::int AS Status
            FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id WHERE r.RefundKey=@refundKey
            """,new{refundKey});
        Assert.AreEqual(new CleaningRefundLedger(shortOffer.price,remainder,remainder,0m,earnings,ledger.FundTransactionId,6),ledger);
        TestContext.WriteLine($"CLEANING_SHORT\t{shortOffer.offerId}\t{shortKey}\t{shortReportKey}\t{dispute.GetProperty("id").GetGuid()}\t{refundKey}\t{ledger.FundTransactionId}\t{reported}\t{acceptedMinutes}\t{ledger.Paid:F2}\t{earnings:F2}\t{remainder:F2}");

        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(status,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    private sealed class CleaningTestClock(DateTimeOffset value):TimeProvider
    {
        private long _ticks=value.UtcTicks;
        public override DateTimeOffset GetUtcNow()=>new(Interlocked.Read(ref _ticks),TimeSpan.Zero);
        public void Set(DateTimeOffset now)=>Interlocked.Exchange(ref _ticks,now.UtcTicks);
    }
    private sealed record CleaningEarned(int Completed,decimal Prepaid,decimal Revenue,int StockReservations);
    private sealed record CleaningRefundLedger(decimal Paid,decimal Amount,decimal PrepaidAmount,decimal Residual,
        decimal Earned,long FundTransactionId,int Status);
}
