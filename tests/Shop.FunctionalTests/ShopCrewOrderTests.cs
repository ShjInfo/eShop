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
    private async Task VerifyCrewOrdersAsync(string category,HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,
        Random random,CleaningTestClock clock,Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        var seller=root+"/api/crew";
        var buyer=Guid.NewGuid();
        var a=Guid.NewGuid();
        var b=Guid.NewGuid();
        var c=Guid.NewGuid();
        var outsider=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) SELECT unnest(@workers),'Viewer'",
            new{workers=new[]{a,b,c}});

        if(category=="S05") await VerifyDisputed("fixed",240,50m,180,false);
        var cap=random.Next(180,280);
        var rate=RandomPrice(random,3611,7529);
        await VerifyDisputed("random",cap,rate,category=="S06"?0:cap-random.Next(17,63),category=="S06");
        if(category=="S05") await VerifyOvertime();

        async Task VerifyDisputed(string variant,int maximum,decimal price,int approvedB,bool absent)
        {
            var start=NextStart();
            var quoteId=Guid.NewGuid();
            var orderKey=Guid.NewGuid();
            var workerCharge=Money(price*maximum/60);
            var total=2*workerCharge;
            var earned=workerCharge+Money(workerCharge*approvedB/maximum);
            var refund=total-earned;
            var offer=new{quoteId,category,buyer,scope=absent?"仓库短时分拣":"仓库临时装卸",startsAt=start,
                minutesPerWorker=maximum,hourlyRate=price,workerA=a,workerB=b,workLocation="隔离验收仓 1 号"};
            var quotePath=$"{root}/commerce/crew-quotes/{quoteId}";
            await Read(HttpMethod.Post,seller+"/quotes",Owner,offer);
            await Expect(HttpMethod.Get,quotePath,outsider,HttpStatusCode.NotFound);
            var shown=await Read(HttpMethod.Get,quotePath,buyer);
            Assert.AreEqual(total,shown.GetProperty("total").GetDecimal());
            Assert.AreEqual(maximum,shown.GetProperty("minutesPerWorker").GetInt32());
            Assert.AreEqual(offer.workLocation,shown.GetProperty("workLocation").GetString());
            var checkout=new{requestId=orderKey,expectedTotal=total};
            await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout with{expectedTotal=total+0.01m});
            var ordered=await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
            await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
            Assert.HasCount(2,ordered.GetProperty("items").EnumerateArray().ToArray());
            var work=$"{root}/commerce/crew-orders/{orderKey}";
            await Expect(HttpMethod.Get,work,outsider,HttpStatusCode.NotFound);

            foreach(var worker in new[]{a,b})
            {
                var conflict=offer with{quoteId=Guid.NewGuid(),startsAt=start.AddMinutes(random.Next(1,maximum)),workerA=worker,workerB=c};
                await Read(HttpMethod.Post,seller+"/quotes",Owner,conflict);
                await Expect(HttpMethod.Post,$"{root}/commerce/crew-quotes/{conflict.quoteId}/checkout",buyer,HttpStatusCode.Conflict,
                    checkout with{requestId=Guid.NewGuid()});
            }
            if(variant=="fixed")
            {
                var cleaningId=Guid.NewGuid();
                await Read(HttpMethod.Post,root+"/api/cleaning",Owner,new{offerId=cleaningId,name="同一人员保洁",
                    workScope="核对跨类别占档",addressPrefix="隔离仓",worker=a,startsAt=start.AddMinutes(10),price=100m,extraPrice=45m});
                await Expect(HttpMethod.Post,$"{root}/commerce/cleaning/{cleaningId}/checkout",buyer,HttpStatusCode.Conflict,
                    new{requestId=Guid.NewGuid(),address="隔离仓 1 号",expectedTotal=100m});
            }
            await Expect(HttpMethod.Post,work+"/check-in",a,HttpStatusCode.Conflict);
            await pay(ordered,orderKey);
            var reportedB=absent?0:Math.Min(maximum,approvedB+random.Next(6,26));
            clock.Set(start);
            await Expect(HttpMethod.Post,work+"/check-in",c,HttpStatusCode.NotFound);
            await Read(HttpMethod.Post,work+"/check-in",a);
            await Expect(HttpMethod.Post,work+"/check-out",a,HttpStatusCode.Conflict);
            if(!absent) await Read(HttpMethod.Post,work+"/check-in",b);
            await Expect(HttpMethod.Post,work+"/report",a,HttpStatusCode.Conflict,new{minutes=maximum,extraMinutes=0,note="未结束"});
            if(!absent)
            {
                clock.Set(start.AddMinutes(reportedB));
                await Read(HttpMethod.Post,work+"/check-out",b);
            }
            clock.Set(start.AddMinutes(maximum+1));
            await Expect(HttpMethod.Post,work+"/report",a,HttpStatusCode.Conflict,
                new{minutes=maximum,extraMinutes=0,note="本人仍未签退"});
            await Read(HttpMethod.Post,work+"/check-out",a);
            await Expect(HttpMethod.Post,work+"/report",c,HttpStatusCode.NotFound,new{minutes=maximum,extraMinutes=0,note="未派工"});
            await Expect(HttpMethod.Post,work+"/report",a,HttpStatusCode.Conflict,new{minutes=maximum+1,extraMinutes=0,note="超过上限"});
            var hoursA=await Read(HttpMethod.Post,work+"/report",a,new{minutes=maximum,extraMinutes=0,note="第一位完成约定班次"});
            var reportA=hoursA.GetProperty("reportKey").GetGuid();
            await Read(HttpMethod.Post,$"{work}/reports/{reportA}/confirm",buyer);
            await Expect(HttpMethod.Post,work+"/settle",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,work+"/report",b,HttpStatusCode.Conflict,
                new{minutes=reportedB+1,extraMinutes=0,note="超过本人签到签退分钟"});
            var hoursB=absent
                ? await Read(HttpMethod.Post,$"{seller}/orders/{orderKey}/absences/{b}",Owner,new{note="第二位缺席，现场仅一人到岗"})
                : await Read(HttpMethod.Post,work+"/report",b,new{minutes=reportedB,extraMinutes=0,note="第二位提交本人申报工时"});
            var reportB=hoursB.GetProperty("reportKey").GetGuid();
            await Expect(HttpMethod.Post,$"{work}/reports/{reportB}/confirm",a,HttpStatusCode.NotFound);
            await Read(HttpMethod.Post,$"{work}/reports/{reportB}/confirm",buyer);
            var assignment=(await Read(HttpMethod.Get,work,buyer)).GetProperty("assignments").EnumerateArray().ToArray();
            Assert.AreEqual(a,assignment.Single(x=>x.GetProperty("reportKey").GetGuid()==reportA).GetProperty("reportedBy").GetGuid());
            Assert.AreEqual(absent?Owner:b,assignment.Single(x=>x.GetProperty("reportKey").GetGuid()==reportB).GetProperty("reportedBy").GetGuid());
            Assert.IsTrue(assignment.All(x=>x.GetProperty("confirmedAt").ValueKind==JsonValueKind.String));
            var firstAttendance=assignment.Single(x=>x.GetProperty("worker").GetGuid()==a);
            var secondAttendance=assignment.Single(x=>x.GetProperty("worker").GetGuid()==b);
            Assert.AreEqual(start,firstAttendance.GetProperty("checkedInAt").GetDateTimeOffset());
            Assert.AreEqual(start.AddMinutes(maximum+1),firstAttendance.GetProperty("checkedOutAt").GetDateTimeOffset());
            Assert.AreEqual(absent?JsonValueKind.Null:JsonValueKind.String,secondAttendance.GetProperty("checkedInAt").ValueKind);
            if(!absent) Assert.AreEqual(start.AddMinutes(reportedB),secondAttendance.GetProperty("checkedOutAt").GetDateTimeOffset());
            TestContext.WriteLine($"CREW_ATTENDANCE\t{orderKey}\t{reportA}\t{start:O}\t{start.AddMinutes(maximum+1):O}\t{reportB}\t{(absent?"—":start.ToString("O"))}\t{(absent?"—":start.AddMinutes(reportedB).ToString("O"))}");

            var buyerCase=$"{root}/commerce/orders/{orderKey}/dispute";
            var caseId=(await Read(HttpMethod.Post,buyerCase,buyer,new{reason=absent?"人员缺席，按实际到岗复核":"第二位实际工时与申报不同"}))
                .GetProperty("id").GetGuid();
            await Expect(HttpMethod.Post,work+"/settle",buyer,HttpStatusCode.Conflict);
            var adminCase=$"{root}/api/order-dispute-review/{orderKey}";
            await Expect(HttpMethod.Post,adminCase+"/decision",Admin,HttpStatusCode.Conflict,new{reason="勿跳过逐人工时",refundAmount=0});
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("""
                SELECT count(*)::int FROM dbo.AccountsReceivable r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey}));
            Assert.AreEqual(total,await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",
                new{orderKey}));
            var verdict=new{workers=new[]{
                new{reportKey=reportA,minutes=maximum,extraMinutes=0},new{reportKey=reportB,minutes=approvedB,extraMinutes=0}},
                reason="按两份报告及现场工时凭据核准，差额返回原付款"};
            var review=$"{root}/api/crew-review/{orderKey}";
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,verdict);
            await Read(HttpMethod.Post,buyerCase+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement=$"第二位有效 {approvedB} 分钟"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,
                new{requestId=Guid.NewGuid(),statement=$"对照在场记录，第一位 {maximum} 分钟，第二位 {approvedB} 分钟"});
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,
                verdict with{workers=new[]{verdict.workers[0],verdict.workers[1] with{minutes=reportedB+1}}});
            settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
            var decision=await Read(HttpMethod.Post,review,Admin,verdict);
            Assert.AreEqual(earned,decision.GetProperty("earnedAmount").GetDecimal());
            Assert.AreEqual(refund,decision.GetProperty("refundAmount").GetDecimal());
            var refundKey=decision.GetProperty("refunds")[0].GetProperty("refundKey").GetGuid();
            await Expect(HttpMethod.Post,adminCase+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
            settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
            await db.ExecuteAsync("UPDATE dbo.CrewRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
            Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,verdict)).GetProperty("refunds")[0].GetProperty("refundKey").GetGuid());
            var receipt=await Receipt(orderKey,refundKey,total,earned,refund);
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,adminCase+"/refund",Admin,new{refundKey})).GetProperty("state").GetString());
            Assert.AreEqual("Refunded",(await Read(HttpMethod.Get,work,buyer)).GetProperty("state").GetString());
            if(variant=="fixed")
            {
                Assert.AreEqual(480,maximum*2);
                Assert.AreEqual(420,maximum+approvedB);
                Assert.AreEqual(400m,receipt.Paid);
                Assert.AreEqual(350m,receipt.Earned);
                Assert.AreEqual(50m,receipt.Amount);
            }
            TestContext.WriteLine($"CREW_DISPUTE\t{category}\t{variant}\t{quoteId}\t{orderKey}\t{receipt.PaymentKey}\t{reportA}\t{reportB}\t{caseId}\t{refundKey}\t{receipt.FundTransactionId}\t{maximum}\t{reportedB}\t{approvedB}\t{price:F2}\t{total:F2}\t{earned:F2}\t{refund:F2}");
        }

        async Task VerifyOvertime()
        {
            var start=NextStart();
            var maximum=random.Next(150,229);
            var price=RandomPrice(random,3621,6859);
            var overtime=random.Next(25,61);
            var extraWorked=random.Next(10,overtime);
            var quoteId=Guid.NewGuid();
            var orderKey=Guid.NewGuid();
            var child=Guid.NewGuid();
            var amount=2*Money(price*maximum/60);
            var extraAmount=Money(price*overtime/60);
            var extraEarned=Money(extraAmount*extraWorked/overtime);
            var offer=new{quoteId,category,buyer,scope="仓库延时装卸",startsAt=start,minutesPerWorker=maximum,hourlyRate=price,workerA=a,workerB=b,workLocation="隔离验收仓 1 号"};
            var rival=offer with{quoteId=Guid.NewGuid(),workerA=b,workerB=c};
            await Read(HttpMethod.Post,seller+"/quotes",Owner,offer);
            await Read(HttpMethod.Post,seller+"/quotes",Owner,rival);
            var contenders=new[]{offer.quoteId,rival.quoteId};
            var requests=new[]{orderKey,Guid.NewGuid()};
            var race=await Task.WhenAll(contenders.Select((id,i)=>SendAsync(api,HttpMethod.Post,
                $"{root}/commerce/crew-quotes/{id}/checkout",buyer,new{requestId=requests[i],expectedTotal=amount})));
            using var first=race[0];
            using var second=race[1];
            Assert.AreEqual(1,race.Count(r=>r.IsSuccessStatusCode));
            Assert.AreEqual(1,race.Count(r=>r.StatusCode==HttpStatusCode.Conflict));
            var winner=first.IsSuccessStatusCode?0:1;
            orderKey=requests[winner];
            var other=winner==0?a:c;
            var work=$"{root}/commerce/crew-orders/{orderKey}";
            var management=$"{seller}/orders/{orderKey}";
            var proposal=new{worker=b,minutes=overtime,reason="客户可能需要继续装卸"};
            clock.Set(start);
            await Expect(HttpMethod.Post,management+"/extra",Owner,HttpStatusCode.Conflict,proposal);
            await pay(await race[winner].Content.ReadFromJsonAsync<JsonElement>(Ct),orderKey);
            await Read(HttpMethod.Post,work+"/check-in",b);
            await Read(HttpMethod.Post,work+"/check-in",other);
            var change=await Read(HttpMethod.Post,management+"/extra",Owner,proposal);
            var extraKey=change.GetProperty("extraKey").GetGuid();
            Assert.AreEqual(extraAmount,change.GetProperty("amount").GetDecimal());
            var checkout=new{requestId=child,extraKey,expectedTotal=extraAmount};
            await Expect(HttpMethod.Post,work+"/extra-checkout",Owner,HttpStatusCode.NotFound,checkout);
            await Expect(HttpMethod.Post,work+"/extra-checkout",buyer,HttpStatusCode.Conflict,checkout with{expectedTotal=extraAmount+0.01m});
            await Expect(HttpMethod.Post,work+"/report",b,HttpStatusCode.Conflict,
                new{minutes=maximum,extraMinutes=extraWorked,note="加项尚未购付"});
            var extra=await Read(HttpMethod.Post,work+"/extra-checkout",buyer,checkout);
            await Expect(HttpMethod.Post,work+"/report",b,HttpStatusCode.Conflict,
                new{minutes=maximum,extraMinutes=extraWorked,note="客户已确认但尚未到账"});
            await pay(extra,child);
            var collision=offer with{quoteId=Guid.NewGuid(),startsAt=start.AddMinutes(maximum+3),workerA=b,workerB=other};
            await Read(HttpMethod.Post,seller+"/quotes",Owner,collision);
            await Expect(HttpMethod.Post,$"{root}/commerce/crew-quotes/{collision.quoteId}/checkout",buyer,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),expectedTotal=amount});
            clock.Set(start.AddMinutes(maximum));
            await Read(HttpMethod.Post,work+"/check-out",other);
            clock.Set(start.AddMinutes(maximum+extraWorked));
            await Read(HttpMethod.Post,work+"/check-out",b);
            clock.Set(start.AddMinutes(maximum+overtime));
            var reportB=(await Read(HttpMethod.Post,work+"/report",b,
                new{minutes=maximum,extraMinutes=extraWorked,note="本人部分延时已完成"})).GetProperty("reportKey").GetGuid();
            var reportOther=(await Read(HttpMethod.Post,work+"/report",other,
                new{minutes=maximum,extraMinutes=0,note="本人原班次已完成"})).GetProperty("reportKey").GetGuid();
            await Read(HttpMethod.Post,$"{work}/reports/{reportB}/confirm",buyer);
            await Read(HttpMethod.Post,$"{work}/reports/{reportOther}/confirm",buyer);
            var expectedRefund=extraAmount-extraEarned;
            var settled=await Read(HttpMethod.Post,work+"/settle",buyer);
            Assert.AreEqual(amount+extraEarned,settled.GetProperty("earnedAmount").GetDecimal());
            Assert.AreEqual(expectedRefund,settled.GetProperty("refundAmount").GetDecimal());
            var refundKey=settled.GetProperty("refunds")[0].GetProperty("refundKey").GetGuid();
            var receipt=await Receipt(child,refundKey,extraAmount,extraEarned,expectedRefund);
            var mainPayment=await db.QuerySingleAsync<Guid>("""
                SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                WHERE o.ShopOrderKey=@orderKey AND o.OrderStatus=6 AND o.PrepaidAmount=0
                """,new{orderKey});
            await VerifyGatewayRefundAsync(gateway,mainPayment,orderKey,0);
            Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,work+"/settle",buyer)).GetProperty("refunds")[0].GetProperty("refundKey").GetGuid());
            TestContext.WriteLine($"CREW_EXTRA\t{contenders[winner]}\t{orderKey}\t{mainPayment}\t{child}\t{receipt.PaymentKey}\t{extraKey}\t{reportB}\t{reportOther}\t{refundKey}\t{receipt.FundTransactionId}\t{maximum}\t{overtime}\t{extraWorked}\t{amount:F2}\t{extraAmount:F2}\t{extraEarned:F2}\t{expectedRefund:F2}");
        }

        DateTimeOffset NextStart()=>DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().AddMinutes(random.Next(25,55)).ToUnixTimeSeconds());

        async Task<ServiceTestPayment> Receipt(Guid orderKey,Guid refundKey,decimal paid,decimal earned,decimal refund)
        {
            await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new{refundKey})==1);
            var result=await db.QuerySingleAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
                WHERE o.ShopOrderKey=@orderKey AND r.RefundKey=@refundKey
                """,new{orderKey,refundKey});
            Assert.AreEqual(paid,result.Paid);
            Assert.AreEqual(earned,result.Earned);
            Assert.AreEqual(refund,result.Amount);
            Assert.AreEqual(0m,result.Residual);
            await VerifyGatewayRefundAsync(gateway,result.PaymentKey,orderKey,refund);
            return result;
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
