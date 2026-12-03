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
    private async Task VerifyOccasionOrdersAsync(string category,HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,
        Random random,CleaningTestClock clock,Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        var buyer=Guid.NewGuid();
        var outsider=Guid.NewGuid();
        var staff=Enumerable.Range(0,4).Select(_=>Guid.NewGuid()).ToArray();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@worker,'Viewer')",staff.Select(worker=>new{worker}));
        if(category=="S16") await WalkAsync(fixedPrices:true);
        await WalkAsync(fixedPrices:false);

        async Task WalkAsync(bool fixedPrices)
        {
            var randomPrice=RandomPrice(random,7000,26800);
            var start=clock.GetUtcNow().AddHours(1);
            var duration=random.Next(45,90);
            var completion=start.AddHours(3);
            var due=completion.AddHours(2);
            var lines=category switch
            {
                "S15"=>new[]{Line("Reception","迎宾一岗",0,start,start.AddMinutes(duration),1,randomPrice),
                    Line("Reception","迎宾二岗",1,start,start.AddMinutes(duration),1,randomPrice+30m)},
                "S16"=>new[]{Line("Hosting","主持流程",0,start,start.AddMinutes(duration),1,fixedPrices?700m:randomPrice),
                    Line("Performance","原定节目",1,start.AddMinutes(20),start.AddMinutes(duration),1,fixedPrices?500m:randomPrice+100m)},
                "S17"=>new[]{Line("Coverage","现场跟拍",0,start,start.AddMinutes(duration),duration,RandomPrice(random,195,499)),
                    Line("Photo","交付作品清单",0,completion,completion.AddHours(1),random.Next(7,15),RandomPrice(random,1590,3499))},
                _=>new[]{Line("Setup","现场布置",0,start,start.AddMinutes(duration),1,randomPrice),
                    Line("Material","租赁道具，归还后确认",1,start,completion,2,RandomPrice(random,1435,5200),"Rental"),
                    Line("Teardown","撤场",0,completion,completion.AddHours(1),1,randomPrice+20m)}
            };
            var title=category switch{"S15"=>"开业礼仪接待","S16"=>"庆典主持与节目","S17"=>"现场摄影交付",_=>"开业花艺布置"};
            var key=Guid.NewGuid();
            var amount=lines.Sum(line=>line.Units*line.UnitPrice);
            var quote=new{quoteKey=key,category,buyer,title,location="隔离礼艺场地",dueAt=due,lines};
            await Read(HttpMethod.Post,root+"/api/occasion/quotes",Owner,quote);
            Assert.AreEqual(amount,(await Read(HttpMethod.Get,QuotePath(key),buyer)).GetProperty("total").GetDecimal());
            var orderKey=Guid.NewGuid();
            var request=new{requestId=orderKey,expectedTotal=amount};
            await Expect(HttpMethod.Post,QuotePath(key)+"/checkout",buyer,HttpStatusCode.Conflict,request);
            await Expect(HttpMethod.Post,QuotePath(key)+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=amount+1m});
            await Read(HttpMethod.Post,QuotePath(key)+"/approve",buyer,new{expectedTotal=amount});
            var order=await Read(HttpMethod.Post,QuotePath(key)+"/checkout",buyer,request);
            Assert.AreEqual(amount,order.GetProperty("total").GetDecimal());
            var duplicateKey=Guid.NewGuid();
            await Read(HttpMethod.Post,root+"/api/occasion/quotes",Owner,quote with{quoteKey=duplicateKey,buyer=outsider,
                lines=lines.Select(x=>x with{LineKey=Guid.NewGuid()}).ToArray()});
            await Read(HttpMethod.Post,QuotePath(duplicateKey)+"/approve",outsider,new{expectedTotal=amount});
            await Expect(HttpMethod.Post,QuotePath(duplicateKey)+"/checkout",outsider,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),expectedTotal=amount});
            await pay(order,orderKey);
            var firstWorker=staff[0];
            Guid? changeKey=null;
            if(category is "S15" or "S16")
            {
                var line=category=="S15"?lines[0]:lines[1];
                changeKey=Guid.NewGuid();
                var change=$"{OrderPath(orderKey)}/changes/{changeKey}";
                await Read(HttpMethod.Post,$"{root}/api/occasion/orders/{orderKey}/lines/{line.LineKey}/substitute",Owner,
                    new{changeKey,worker=staff[2],terms=category=="S15"?"替补迎宾人员":"备选节目"});
                var pending=await Read(HttpMethod.Get,change,buyer);
                Assert.AreEqual(staff[2],pending.GetProperty("worker").GetGuid());
                Assert.AreEqual(JsonValueKind.Null,pending.GetProperty("accepted").ValueKind);
                if(category=="S15")
                {
                    await Expect(HttpMethod.Post,change,Owner,HttpStatusCode.NotFound,new{accepted=true});
                    await Read(HttpMethod.Post,change,buyer,new{accepted=true});
                    firstWorker=staff[2];
                }
            }

            clock.Set(start.AddMinutes(duration));
            var first=lines[0];
            if(category=="S15") await Expect(HttpMethod.Post,ProofPath(orderKey,first.LineKey),staff[0],HttpStatusCode.NotFound,
                new{proofKey=Guid.NewGuid(),unitsDelivered=1,evidence="未获授权的原人员"});
            if(category=="S16") await Expect(HttpMethod.Post,ProofPath(orderKey,lines[1].LineKey),staff[2],HttpStatusCode.NotFound,
                new{proofKey=Guid.NewGuid(),unitsDelivered=1,evidence="未获确认的替换节目"});
            if(category=="S17") await Expect(HttpMethod.Post,ProofPath(orderKey,first.LineKey),staff[0],HttpStatusCode.Conflict,
                new{proofKey=Guid.NewGuid(),unitsDelivered=duration+1,evidence="尝试按超量时长计费"});
            var firstProof=await ReportAndAcceptAsync(orderKey,first,firstWorker,first.Units,null);
            Guid? secondProof=null;
            var delivered=0;
            if(category=="S17")
            {
                clock.Set(completion.AddMinutes(10));
                delivered=random.Next(1,lines[1].Units);
                secondProof=await ReportAndAcceptAsync(orderKey,lines[1],staff[0],delivered,null);
            }
            else if(category=="S18")
            {
                clock.Set(completion.AddMinutes(10));
                delivered=lines[1].Units;
                await Expect(HttpMethod.Post,ProofPath(orderKey,lines[1].LineKey),staff[1],HttpStatusCode.Conflict,
                    new{proofKey=Guid.NewGuid(),unitsDelivered=delivered,evidence="租赁材料尚无归还凭据",rentalReturned=false});
                secondProof=await ReportAndAcceptAsync(orderKey,lines[1],staff[1],delivered,true);
            }
            var disputePath=$"{root}/commerce/orders/{orderKey}/dispute";
            var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="按约定分项核对缺失服务或交付数量"});
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="确认已验收部分，其余未收到"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,new{requestId=Guid.NewGuid(),statement="提交已完成的派工及交付记录"});
            await Expect(HttpMethod.Post,OrderPath(orderKey)+"/settle",buyer,HttpStatusCode.Conflict);
            clock.Set(due.AddSeconds(1));
            var earned=first.Units*first.UnitPrice+delivered*lines[1].UnitPrice;
            var refund=amount-earned;
            var retained=secondProof.HasValue?new[]{first.LineKey,lines[1].LineKey}:new[]{first.LineKey};
            var review=$"{root}/api/occasion-review/{orderKey}/resolve";
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,new{retain=new[]{lines[^1].LineKey,Guid.NewGuid()},
                reason="没有这个凭据"});
            var decision=new{retain=retained,reason="根据双方证据与档期、实际数量、材料归还分别处理"};
            settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
            var approved=await Read(HttpMethod.Post,review,Admin,decision);
            Assert.AreEqual(earned,approved.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(refund,approved.GetProperty("approvedRefund").GetDecimal());
            Assert.AreEqual(0m,approved.GetProperty("refundedAmount").GetDecimal());
            var refundKey=approved.GetProperty("refundKey").GetGuid();
            var finalize=$"{root}/api/order-dispute-review/{orderKey}/refund";
            await Expect(HttpMethod.Post,finalize,Admin,HttpStatusCode.Conflict,new{refundKey});
            settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
            await db.ExecuteAsync("UPDATE dbo.OccasionRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
            await Read(HttpMethod.Post,review,Admin,decision);
            await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",
                new{refundKey}));
            var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey});
            Assert.AreEqual(amount,funds.Paid);
            Assert.AreEqual(earned,funds.Earned);
            Assert.AreEqual(refund,funds.Amount);
            Assert.AreEqual(0m,funds.Residual);
            await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,orderKey,refund);
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,finalize,Admin,new{refundKey})).GetProperty("state").GetString());
            TestContext.WriteLine($"OCCASION_CASE\t{category}\t{fixedPrices}\t{key}\t{orderKey}\t{funds.PaymentKey}\t{changeKey}\t{first.LineKey}\t{firstProof}\t{lines[1].LineKey}\t{secondProof}\t{dispute.GetProperty("id").GetGuid()}\t{refundKey}\t{funds.FundTransactionId}\t{first.Units}\t{delivered}\t{funds.Paid:F2}\t{funds.Earned:F2}\t{funds.Amount:F2}");
        }

        async Task<Guid> ReportAndAcceptAsync(Guid key,OccasionTestLine line,Guid worker,int units,bool? rentalReturned)
        {
            var proofKey=Guid.NewGuid();
            var path=ProofPath(key,line.LineKey);
            await Read(HttpMethod.Post,path,worker,new{proofKey,unitsDelivered=units,evidence=$"隔离履约报告、明细 {line.Kind}，实际 {units} 项",
                rentalReturned});
            var proof=await Read(HttpMethod.Get,path,buyer);
            Assert.AreEqual(units,proof.GetProperty("unitsDelivered").GetInt32());
            Assert.AreEqual(proofKey,proof.GetProperty("proofKey").GetGuid());
            await Expect(HttpMethod.Get,path,outsider,HttpStatusCode.NotFound);
            await Read(HttpMethod.Post,$"{OrderPath(key)}/lines/{line.LineKey}/accept",buyer,new{proofKey});
            return proofKey;
        }

        OccasionTestLine Line(string kind,string terms,int worker,DateTimeOffset starts,DateTimeOffset ends,int count,decimal price,string? material=null)=>
            new(Guid.NewGuid(),kind,terms,staff[worker],starts,ends,count,price,material);
        static string QuotePath(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-quotes/{key}";
        static string OrderPath(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-orders/{key}";
        static string ProofPath(Guid key,Guid line)=>$"{OrderPath(key)}/lines/{line}/proof";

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

    private sealed record OccasionTestLine(Guid LineKey,string Kind,string Terms,Guid Worker,DateTimeOffset StartsAt,DateTimeOffset EndsAt,
        int Units,decimal UnitPrice,string? MaterialDisposition);
}
