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
    private async Task VerifyEventOrdersAsync(string category,HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,
        Random random,CleaningTestClock clock,Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        var buyer=Guid.NewGuid();
        var outsider=Guid.NewGuid();
        if(category=="S13")
        {
            await VerifyCourseAsync(2,80m);
            await VerifyCourseAsync(random.Next(2,5),RandomPrice(random,1001,8721));
        }
        else
        {
            await VerifyCancellationAsync(0);
            await VerifyCancellationAsync(RandomPrice(random,1211,9421));
            await VerifyCancellationAsync(RandomPrice(random,1211,9421),withDispute:true);
        }

        async Task VerifyCourseAsync(int seats,decimal price)
        {
            var session=await PublishAsync(seats,price);
            var key=Guid.NewGuid();
            var names=Enumerable.Range(1,seats).Select(i=>$"参加人 {i}").ToArray();
            var input=new{requestId=key,expectedAmount=price*seats,attendees=names};
            await Expect(HttpMethod.Post,EventPath(session.Key)+"/register",buyer,HttpStatusCode.Conflict,
                input with{expectedAmount=price*seats-0.01m});
            var booked=await Read(HttpMethod.Post,EventPath(session.Key)+"/register",buyer,input);
            var order=booked.GetProperty("order");
            Assert.AreEqual(price*seats,order.GetProperty("total").GetDecimal());
            Assert.AreEqual(key,(await Read(HttpMethod.Post,EventPath(session.Key)+"/register",buyer,input)).GetProperty("registrationKey").GetGuid());
            Assert.AreEqual(JsonValueKind.Null,booked.GetProperty("seats")[0].GetProperty("admissionCode").ValueKind);
            await Expect(HttpMethod.Post,EventPath(session.Key)+"/register",outsider,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),expectedAmount=price,attendees=new[]{"候补人"}});
            await Expect(HttpMethod.Get,RegistrationPath(key),outsider,HttpStatusCode.NotFound);
            await pay(order,key);
            var tickets=(await Read(HttpMethod.Get,RegistrationPath(key),buyer)).GetProperty("seats");
            var first=tickets[0].GetProperty("seatKey").GetGuid();
            var second=tickets[1].GetProperty("seatKey").GetGuid();
            var code=tickets[0].GetProperty("admissionCode").GetGuid();
            Assert.AreNotEqual(code,tickets[1].GetProperty("admissionCode").GetGuid());
            await Expect(HttpMethod.Post,ScanPath(key,first),Owner,HttpStatusCode.Conflict,new{admissionCode=code});
            clock.Set(session.Starts.AddMinutes(1));
            await Expect(HttpMethod.Post,ScanPath(key,second),Owner,HttpStatusCode.Conflict,new{admissionCode=code});
            using(var denied=await SendAsync(api,HttpMethod.Post,ScanPath(key,first),outsider,new{admissionCode=code}))
                Assert.IsFalse(denied.IsSuccessStatusCode);
            var scanned=await Read(HttpMethod.Post,ScanPath(key,first),Owner,new{admissionCode=code});
            Assert.AreEqual(first,scanned.GetProperty("seatKey").GetGuid());
            await Expect(HttpMethod.Post,ScanPath(key,first),Owner,HttpStatusCode.Conflict,new{admissionCode=code});
            var disputePath=$"{root}/commerce/orders/{key}/dispute";
            var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="其余席位到场后未获接待"});
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="仅第一席获准参加"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{key}/evidence",Owner,
                new{requestId=Guid.NewGuid(),statement="场次只核销第一席，其余席位未入场"});
            var secondCode=tickets[1].GetProperty("admissionCode").GetGuid();
            await Expect(HttpMethod.Post,ScanPath(key,second),Owner,HttpStatusCode.Conflict,new{admissionCode=secondCode});
            clock.Set(session.Ends.AddMinutes(1));
            var refundAmount=price*(seats-1);
            var decision=new{reason="根据双方证据与逐席核销日志确认差额"};
            await Expect(HttpMethod.Post,RegistrationPath(key)+"/settle",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,$"{root}/api/order-dispute-review/{key}/decision",Admin,HttpStatusCode.Conflict,
                new{reason="通用入口不能替代活动复核",refundAmount});
            var decisionPath=$"{root}/api/event-registration-review/{key}/resolve";
            settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
            var approved=await Read(HttpMethod.Post,decisionPath,Admin,decision);
            Assert.AreEqual(1,approved.GetProperty("deliveredSeats").GetInt32());
            Assert.AreEqual(price,approved.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(refundAmount,approved.GetProperty("approvedRefund").GetDecimal());
            Assert.AreEqual(0m,approved.GetProperty("refundedAmount").GetDecimal());
            var refundKey=approved.GetProperty("refundKey").GetGuid();
            var finalize=$"{root}/api/order-dispute-review/{key}/refund";
            await Expect(HttpMethod.Post,finalize,Admin,HttpStatusCode.Conflict,new{refundKey});
            settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
            await db.ExecuteAsync("UPDATE dbo.EventRegistrationRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
            Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,decisionPath,Admin,decision)).GetProperty("refundKey").GetGuid());
            var funds=await VerifyRefundAsync(key,price*seats,price,refundAmount);
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,finalize,Admin,new{refundKey})).GetProperty("state").GetString());
            TestContext.WriteLine($"EVENT_COURSE\t{session.Key}\t{key}\t{funds.PaymentKey}\t{first}\t{second}\t{dispute.GetProperty("id").GetGuid()}\t{refundKey}\t{funds.FundTransactionId}\t{seats}\t{funds.Paid:F2}\t{funds.Earned:F2}\t{funds.Amount:F2}");
        }

        async Task VerifyCancellationAsync(decimal price,bool withDispute=false)
        {
            var capacity=random.Next(1,4);
            var session=await PublishAsync(capacity,price);
            var key=Guid.NewGuid();
            var names=Enumerable.Range(1,capacity).Select(i=>$"讲座报名人 {i}").ToArray();
            var amount=price*capacity;
            if(price==0) settings["Payments:Gateway:BaseUrl"]=null;
            var booked=await Read(HttpMethod.Post,EventPath(session.Key)+"/register",buyer,
                new{requestId=key,expectedAmount=amount,attendees=names});
            var order=booked.GetProperty("order");
            if(price==0)
            {
                Assert.AreEqual(JsonValueKind.Null,order.ValueKind);
                Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopOrder WHERE ShopOrderKey=@key",new{key}));
            }
            else
            {
                Assert.AreEqual(amount,order.GetProperty("total").GetDecimal());
                await pay(order,key);
            }
            await Expect(HttpMethod.Post,EventPath(session.Key)+"/register",outsider,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),expectedAmount=price,attendees=new[]{"候补人"}});
            var before=await Read(HttpMethod.Get,RegistrationPath(key),buyer);
            var ticket=before.GetProperty("seats")[0];
            var actualSeat=ticket.GetProperty("seatKey").GetGuid();
            var code=ticket.GetProperty("admissionCode").GetGuid();
            Guid? disputeId=null;
            if(withDispute)
            {
                var buyerDispute=$"{root}/commerce/orders/{key}/dispute";
                var opened=await Read(HttpMethod.Post,buyerDispute,buyer,new{reason="活动无法举行，请核对已付票款"});
                disputeId=opened.GetProperty("id").GetGuid();
                await Read(HttpMethod.Post,buyerDispute+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="原付款已到账"});
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{key}/evidence",Owner,
                    new{requestId=Guid.NewGuid(),statement="场地停用，场次已取消"});
            }
            var cancel=$"{root}/api/event-sessions/{session.Key}/cancel";
            var canceled=await Read(HttpMethod.Post,cancel,Owner,new{reason="场地停用，主办取消该场次"});
            Assert.AreEqual("场地停用，主办取消该场次",canceled.GetProperty("cancelReason").GetString());
            await Read(HttpMethod.Post,cancel,Owner,new{reason="场地停用，主办取消该场次"});
            await Expect(HttpMethod.Post,EventPath(session.Key)+"/register",outsider,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),expectedAmount=price,attendees=new[]{"候补人"}});
            clock.Set(session.Starts.AddMinutes(1));
            await Expect(HttpMethod.Post,ScanPath(key,actualSeat),Owner,HttpStatusCode.Conflict,new{admissionCode=code});
            if(price==0)
            {
                var view=await Read(HttpMethod.Get,RegistrationPath(key),buyer);
                Assert.AreEqual("Cancelled",view.GetProperty("state").GetString());
                Assert.AreEqual(JsonValueKind.Null,view.GetProperty("seats")[0].GetProperty("admissionCode").ValueKind);
                settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
                TestContext.WriteLine($"EVENT_FREE_CANCEL\t{session.Key}\t{key}\t{actualSeat}\t{capacity}");
            }
            else
            {
                if(withDispute)
                {
                    await Expect(HttpMethod.Post,RegistrationPath(key)+"/settle",buyer,HttpStatusCode.Conflict);
                    var reviewed=await Read(HttpMethod.Post,$"{root}/api/event-registration-review/{key}/resolve",Admin,
                        new{reason="确认场次取消，无任何已核销席位，票款全退"});
                    Assert.AreEqual(amount,reviewed.GetProperty("approvedRefund").GetDecimal());
                }
                var funds=await VerifyRefundAsync(key,amount,0m,amount);
                if(withDispute)
                    Assert.AreEqual("closed",(await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{key}/refund",Admin,
                        new{refundKey=funds.RefundKey})).GetProperty("state").GetString());
                TestContext.WriteLine($"EVENT_PAID_CANCEL\t{session.Key}\t{key}\t{funds.PaymentKey}\t{actualSeat}\t{funds.RefundKey}\t{funds.FundTransactionId}\t{capacity}\t{amount:F2}\t{disputeId}");
            }
        }

        async Task<ServiceTestPayment> VerifyRefundAsync(Guid key,decimal paid,decimal earned,decimal refund)
        {
            await wait(async()=>await db.ExecuteScalarAsync<bool>("""
                SELECT EXISTS(SELECT 1 FROM dbo.EventRegistration r JOIN dbo.EventRegistrationRefund f ON f.OrderId=r.OrderId
                    WHERE r.RegistrationKey=@key AND f.AppliedAt IS NOT NULL)
                """,new{key}));
            var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
                JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@key
                """,new{key});
            Assert.AreEqual(paid,funds.Paid);
            Assert.AreEqual(earned,funds.Earned);
            Assert.AreEqual(refund,funds.Amount);
            Assert.AreEqual(0m,funds.Residual);
            await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,key,refund);
            return funds;
        }

        async Task<(Guid Key,DateTimeOffset Starts,DateTimeOffset Ends)> PublishAsync(int capacity,decimal price)
        {
            var key=Guid.NewGuid();
            var starts=clock.GetUtcNow().AddHours(1);
            var ends=starts.AddMinutes(random.Next(35,100));
            var published=await Read(HttpMethod.Post,root+"/api/event-sessions",Owner,
                new{sessionKey=key,category,title=category=="S13"?"小班烘焙课":"社区讲座",location="隔离活动场地",
                    startsAt=starts,endsAt=ends,capacity,seatPrice=price});
            Assert.AreEqual(key,published.GetProperty("sessionKey").GetGuid());
            Assert.AreEqual(capacity,(await Read(HttpMethod.Get,EventPath(key),buyer)).GetProperty("capacity").GetInt32());
            return(key,starts,ends);
        }

        static string EventPath(Guid key)=>$"/api/hosted-shops/1/commerce/event-sessions/{key}";
        static string RegistrationPath(Guid key)=>$"/api/hosted-shops/1/commerce/event-registrations/{key}";
        static string ScanPath(Guid key,Guid seat)=>$"/api/hosted-shops/1/api/event-sessions/registrations/{key}/seats/{seat}/check-in";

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
