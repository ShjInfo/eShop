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
    private async Task VerifyConsultationOrdersAsync(HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,
        Random random,CleaningTestClock clock,Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        var seller=root+"/api/crew";
        var providers=root+"/api/consultation-providers";
        var buyer=Guid.NewGuid();
        var anotherBuyer=Guid.NewGuid();
        var worker=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@worker,'Viewer')",new{worker});
        var fee=RandomPrice(random,5400,16350);
        var start=NextStart();
        var admission=new{worker,evidenceReference="隔离夹具·平台核准编号",approvedUntil=start.AddHours(36),active=true};
        var quote=new{quoteId=Guid.NewGuid(),category="S07",scope="标准法务初询",startsAt=start,minutesPerWorker=30,
            workerA=worker,packagePrice=fee,consultationMode="remote"};
        await Expect(HttpMethod.Post,seller+"/quotes",Owner,HttpStatusCode.Conflict,quote);
        await Expect(HttpMethod.Post,providers,Owner,HttpStatusCode.Forbidden,admission);
        var approved=(await Read(HttpMethod.Post,providers,Admin,admission)).GetProperty("approvalKey").GetGuid();
        await Expect(HttpMethod.Post,seller+"/quotes",Owner,HttpStatusCode.Conflict,
            quote with{quoteId=Guid.NewGuid(),startsAt=admission.approvedUntil.AddMinutes(-15)});
        await Read(HttpMethod.Post,seller+"/quotes",Owner,quote);
        await Read(HttpMethod.Post,providers,Admin,admission with{active=false});
        var publicQuote=$"{root}/commerce/crew-quotes/{quote.quoteId}";
        await Expect(HttpMethod.Get,publicQuote,buyer,HttpStatusCode.NotFound);
        await Expect(HttpMethod.Post,publicQuote+"/checkout",buyer,HttpStatusCode.Conflict,
            new{requestId=Guid.NewGuid(),expectedTotal=fee});
        approved=(await Read(HttpMethod.Post,providers,Admin,admission)).GetProperty("approvalKey").GetGuid();
        var (cancelOrder,cancelKey,cancelWork)=await Checkout(quote.quoteId);
        var sameSlot=quote with{quoteId=Guid.NewGuid()};
        await Read(HttpMethod.Post,seller+"/quotes",Owner,sameSlot);
        await Expect(HttpMethod.Post,$"{root}/commerce/crew-quotes/{sameSlot.quoteId}/checkout",anotherBuyer,HttpStatusCode.Conflict,
            new{requestId=Guid.NewGuid(),expectedTotal=fee});
        await pay(cancelOrder,cancelKey);
        Assert.AreEqual(approved,await db.ExecuteScalarAsync<Guid>("""
            SELECT b.ProviderApprovalKey FROM dbo.CrewOrder b JOIN dbo.ShopOrder o ON o.Id=b.OrderId
            WHERE o.ShopOrderKey=@cancelKey
            """,new{cancelKey}));
        await Expect(HttpMethod.Post,cancelWork+"/cancel-consultation",anotherBuyer,HttpStatusCode.NotFound);
        var cancel=(await Read(HttpMethod.Post,cancelWork+"/cancel-consultation",buyer)).GetProperty("refunds")[0];
        var cancelRefund=cancel.GetProperty("refundKey").GetGuid();
        var cancelled=await VerifyRefund(cancelKey,cancelRefund,fee,0,fee);
        TestContext.WriteLine($"CONSULT_CANCEL\t{quote.quoteId}\t{approved}\t{cancelKey}\t{cancelled.PaymentKey}\t{cancelRefund}\t{cancelled.FundTransactionId}\t{fee:F2}");
        var (_,unpaidKey,_)=await Checkout(sameSlot.quoteId);
        await Read(HttpMethod.Post,$"{root}/commerce/orders/{unpaidKey}/cancel",buyer);

        foreach(var absent in new[]{false,true})
        {
            var actual=absent?0:random.Next(11,26);
            var capacity=quote with{quoteId=Guid.NewGuid(),startsAt=NextStart()};
            await Read(HttpMethod.Post,seller+"/quotes",Owner,capacity);
            var (order,key,work)=await Checkout(capacity.quoteId);
            await pay(order,key);
            clock.Set(capacity.startsAt);
            await Expect(HttpMethod.Post,work+"/cancel-consultation",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,work+"/report",worker,HttpStatusCode.Conflict,
                new{minutes=actual,extraMinutes=0,note="预约正在进行"});
            if(!absent)
            {
                await Read(HttpMethod.Post,work+"/check-in",worker);
                clock.Set(capacity.startsAt.AddMinutes(actual));
                await Read(HttpMethod.Post,work+"/check-out",worker);
            }
            clock.Set(capacity.startsAt.AddMinutes(30));
            var actualReport=absent
                ? await Read(HttpMethod.Post,$"{seller}/orders/{key}/absences/{worker}",Owner,new{note="咨询人员未到场，零交付"})
                : await Read(HttpMethod.Post,work+"/report",worker,new{minutes=actual,extraMinutes=0,note="记录实际咨询分钟"});
            var reportKey=actualReport.GetProperty("reportKey").GetGuid();
            await Expect(HttpMethod.Post,work+"/settle",buyer,HttpStatusCode.Conflict);
            var reason=absent?"咨询人员爽约":"咨询时长不足";
            var buyerCase=$"{root}/commerce/orders/{key}/dispute";
            var adminCase=$"{root}/api/order-dispute-review/{key}";
            var dispute=(await Read(HttpMethod.Post,buyerCase,buyer,new{reason})).GetProperty("id").GetGuid();
            await Read(HttpMethod.Post,buyerCase+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement=$"咨询确认 {actual} 分钟"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{key}/evidence",Owner,
                new{requestId=Guid.NewGuid(),statement="核对预约签到和实际结束记录"});
            var verdict=new{workers=new[]{new{reportKey,minutes=actual,extraMinutes=0}},reason="按成交预约条款复核出席及实际时长"};
            var earned=Money(fee*actual/30);
            var refund=fee-earned;
            await Expect(HttpMethod.Post,work+"/settle",buyer,HttpStatusCode.Conflict);
            Assert.AreEqual(fee,await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@key",new{key}));
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("""
                SELECT count(*)::int FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@key
                """,new{key}));
            settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
            var adjustment=await Read(HttpMethod.Post,$"{root}/api/crew-review/{key}",Admin,verdict);
            Assert.AreEqual(earned,adjustment.GetProperty("earnedAmount").GetDecimal());
            Assert.AreEqual(refund,adjustment.GetProperty("refundAmount").GetDecimal());
            var refundKey=adjustment.GetProperty("refunds")[0].GetProperty("refundKey").GetGuid();
            await Expect(HttpMethod.Post,adminCase+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
            settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
            await db.ExecuteAsync("UPDATE dbo.CrewRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
            await Read(HttpMethod.Post,$"{root}/api/crew-review/{key}",Admin,verdict);
            var receipt=await VerifyRefund(key,refundKey,fee,earned,refund);
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,adminCase+"/refund",Admin,new{refundKey})).GetProperty("state").GetString());
            TestContext.WriteLine($"CONSULT_DISPUTE\t{(absent?"no-show":"short")}\t{capacity.quoteId}\t{key}\t{receipt.PaymentKey}\t{reportKey}\t{dispute}\t{refundKey}\t{receipt.FundTransactionId}\t{actual}\t{fee:F2}\t{earned:F2}\t{refund:F2}");
        }

        var fullSession=quote with{quoteId=Guid.NewGuid(),startsAt=NextStart()};
        await Read(HttpMethod.Post,seller+"/quotes",Owner,fullSession);
        await Expect(HttpMethod.Post,$"{root}/commerce/crew-quotes/{fullSession.quoteId}/checkout",buyer,HttpStatusCode.Conflict,
            new{requestId=Guid.NewGuid(),expectedTotal=fee-0.01m});
        var (fullOrder,fullKey,fullWork)=await Checkout(fullSession.quoteId);
        await pay(fullOrder,fullKey);
        clock.Set(fullSession.startsAt);
        await Read(HttpMethod.Post,fullWork+"/check-in",worker);
        clock.Set(fullSession.startsAt.AddMinutes(30));
        await Read(HttpMethod.Post,fullWork+"/check-out",worker);
        var fullReport=(await Read(HttpMethod.Post,fullWork+"/report",worker,
            new{minutes=30,extraMinutes=0,note="按约完成 30 分钟咨询"})).GetProperty("reportKey").GetGuid();
        var confirm=$"{fullWork}/reports/{fullReport}/confirm";
        await Expect(HttpMethod.Post,confirm,Owner,HttpStatusCode.NotFound);
        await Expect(HttpMethod.Post,fullWork+"/settle",buyer,HttpStatusCode.Conflict);
        await Read(HttpMethod.Post,confirm,buyer);
        for(var attempt=0;attempt<2;attempt++)
        {
            var settled=await Read(HttpMethod.Post,fullWork+"/settle",buyer);
            Assert.AreEqual(fee,settled.GetProperty("earnedAmount").GetDecimal());
            Assert.AreEqual(0m,settled.GetProperty("refundAmount").GetDecimal());
            Assert.HasCount(0,settled.GetProperty("refunds").EnumerateArray().ToArray());
        }
        var fullPayment=await db.QuerySingleAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,
                o.PrepaidAmount AS Residual,a.Amount AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
            WHERE o.ShopOrderKey=@fullKey
            """,new{fullKey});
        Assert.AreEqual(fee,fullPayment.Paid);
        Assert.AreEqual(fee,fullPayment.Earned);
        Assert.AreEqual(0m,fullPayment.Residual);
        Assert.IsNull(fullPayment.RefundKey);
        TestContext.WriteLine($"CONSULT_COMPLETE\t{fullSession.quoteId}\t{fullKey}\t{fullPayment.PaymentKey}\t{fullReport}\t30\t{fee:F2}\t{fullPayment.Earned:F2}\t0.00");

        DateTimeOffset NextStart()=>DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().AddMinutes(random.Next(25,46)).ToUnixTimeSeconds());

        async Task<(JsonElement Order,Guid Key,string Work)> Checkout(Guid quoteId)
        {
            var path=$"{root}/commerce/crew-quotes/{quoteId}";
            var displayed=await Read(HttpMethod.Get,path,anotherBuyer);
            Assert.AreEqual(30,displayed.GetProperty("minutesPerWorker").GetInt32());
            Assert.AreEqual("BeforeStartFullOtherwiseByMinutes",displayed.GetProperty("cancellationPolicy").GetString());
            Assert.AreEqual("remote",displayed.GetProperty("consultationMode").GetString());
            Assert.AreEqual(fee,displayed.GetProperty("total").GetDecimal());
            var key=Guid.NewGuid();
            var order=await Read(HttpMethod.Post,path+"/checkout",buyer,new{requestId=key,expectedTotal=fee});
            Assert.HasCount(1,order.GetProperty("items").EnumerateArray().ToArray());
            return (order,key,$"{root}/commerce/crew-orders/{key}");
        }

        async Task<ServiceTestPayment> VerifyRefund(Guid key,Guid refundKey,decimal paid,decimal earned,decimal refund)
        {
            await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new{refundKey})==1);
            var row=await db.QuerySingleAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
                WHERE o.ShopOrderKey=@key AND r.RefundKey=@refundKey
                """,new{key,refundKey});
            Assert.AreEqual(paid,row.Paid);
            Assert.AreEqual(earned,row.Earned);
            Assert.AreEqual(refund,row.Amount);
            Assert.AreEqual(0m,row.Residual);
            await VerifyGatewayRefundAsync(gateway,row.PaymentKey,key,refund);
            return row;
        }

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
}
