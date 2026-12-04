using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task MonthlyMaintenanceS26ConfirmsPaidRepairAndSettlesOrRefundsByVisit()=>VerifyTradeAsync("S26",0);

    private async Task VerifyMonthlyMaintenanceAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string sellerQuotes=root+"/api/occasion/quotes";
        const decimal baseFee=180m;
        const decimal visitFee=90m;
        const decimal repairFee=120m;
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code=="S26");
        var fields=template.Fields.Where(field=>field.Required).ToDictionary(field=>field.Key,Sample);
        fields["description"]="门店设备月度巡检";
        fields["scope"]="冷藏柜温度、密封、电源检查和异常登记";
        fields["months"]="1";
        fields["visits"]="2";
        fields["response_hours"]="4";
        fields["monthly_fee"]="180";
        fields["parts"]="人工按工时，配件按件分别列示，客户确认并支付后施工";
        fields["delivery"]="每次提交巡检报告，月末核对已完成和漏检记录";
        var draftKey=Guid.NewGuid();
        var draft=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey}",Owner,new SaveListingEditDraft("S26",template.Version,template.Example,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength(),draft.GetProperty("missingFields").ToString());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S26"]=draftKey.ToString("D");
        await VerifyMonthlyOrder(disputed:false);
        await VerifyMonthlyOrder(disputed:true);

        async Task VerifyMonthlyOrder(bool disputed)
        {
            var period=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
            var due=period.AddMonths(1);
            var visits=new[]{1,14}.Select(day=>new{lineKey=Guid.NewGuid(),kind="MaintenanceVisit",terms="冷藏柜巡检",
                worker=Owner,startsAt=period.AddDays(day),endsAt=period.AddDays(day).AddHours(3),units=1,unitPrice=visitFee}).ToArray();
            var quoteKey=Guid.NewGuid();
            var order=Guid.NewGuid();
            var quotePath=Quote(quoteKey);
            var orderPath=$"{root}/commerce/occasion-orders/{order}";
            var offer=new{quoteKey,category="S26",buyer,title=template.Example,location="隔离门店",dueAt=due,draftKey,lines=visits,
                maintenancePeriodStart=period};
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.NotFound,offer with{draftKey=Guid.NewGuid()});
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=visits[..1]});
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{visits[0] with{unitPrice=visitFee+1},visits[1]}});
            Assert.AreEqual(baseFee,(await Read(HttpMethod.Post,sellerQuotes,Owner,offer)).GetProperty("total").GetDecimal());
            var checkout=new{requestId=order,expectedTotal=baseFee};
            await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
            await Read(HttpMethod.Post,quotePath+"/approve",buyer,new{expectedTotal=baseFee});
            await pay(await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout),order);
            var first=visits[0].lineKey;
            var second=visits[1].lineKey;
            clock.Set(visits[0].startsAt);
            var firstHandoff=await CheckIn(first);
            var repairQuoteKey=Guid.NewGuid();
            var repairOrder=Guid.NewGuid();
            var chargeQuote=Quote(repairQuoteKey);
            var repair=new{quoteKey=repairQuoteKey,amount=repairFee,terms="更换冷藏柜密封条并调整门体",
                maintenanceCharges=new[]{
                    new{kind="MaintenanceLabor",description="更换及调整人工",quantity=2,unitPrice=40m},
                    new{kind="MaintenancePart",description="冷藏柜密封条",quantity=2,unitPrice=20m}}};
            await Expect(HttpMethod.Post,Seller(first)+"/supplement",Owner,HttpStatusCode.Conflict,repair with{amount=119m});
            var extra=await Read(HttpMethod.Post,Seller(first)+"/supplement",Owner,repair);
            var charges=extra.GetProperty("lines").EnumerateArray().ToDictionary(x=>x.GetProperty("kind").GetString()!);
            Assert.AreEqual(2,charges.Count);
            Assert.AreEqual(repairFee,extra.GetProperty("total").GetDecimal());
            Assert.AreEqual(40m,charges["MaintenanceLabor"].GetProperty("unitPrice").GetDecimal());
            Assert.AreEqual(20m,charges["MaintenancePart"].GetProperty("unitPrice").GetDecimal());
            var chargeKeys=charges.Values.Select(line=>line.GetProperty("lineKey").GetGuid()).ToArray();
            var work=new{key=Guid.NewGuid(),note="巡检后更换密封条两件，调整门体",maintenanceCharges=chargeKeys};
            var repairCheckout=new{requestId=repairOrder,expectedTotal=repairFee};
            await Expect(HttpMethod.Post,Seller(first)+"/work",Owner,HttpStatusCode.Conflict,work);
            await Expect(HttpMethod.Post,chargeQuote+"/checkout",buyer,HttpStatusCode.Conflict,repairCheckout);
            await Expect(HttpMethod.Post,chargeQuote+"/approve",outsider,HttpStatusCode.NotFound,new{expectedTotal=repairFee});
            await Read(HttpMethod.Post,chargeQuote+"/approve",buyer,new{expectedTotal=repairFee});
            var repairPayment=await Read(HttpMethod.Post,chargeQuote+"/checkout",buyer,repairCheckout);
            await Expect(HttpMethod.Post,Seller(first)+"/work",Owner,HttpStatusCode.Conflict,work);
            await pay(repairPayment,repairOrder);
            await Expect(HttpMethod.Post,Seller(first)+"/work",Owner,HttpStatusCode.Conflict,work with{maintenanceCharges=chargeKeys[..1]});
            clock.Set(visits[0].startsAt.AddHours(2));
            await Read(HttpMethod.Post,Seller(first)+"/work",Owner,work);
            var firstProof=await Report(first,"冷藏柜温度正常，故障修复后试机通过");
            Assert.AreEqual(baseFee,(await Funds(order)).Residual);
            Assert.AreEqual(repairFee,(await Funds(repairOrder)).Residual);
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);

            Guid? secondHandoff=null,secondWork=null,secondProof=null,caseId=null,refundKey=null;
            if(disputed)
            {
                var dispute=$"{root}/commerce/orders/{order}/dispute";
                caseId=(await Read(HttpMethod.Post,dispute,buyer,new{reason="核对第二次漏检及已验收维修明细"})).GetProperty("id").GetGuid();
                clock.Set(visits[1].startsAt);
                await Expect(HttpMethod.Post,Seller(second)+"/handoff",Owner,HttpStatusCode.Conflict,
                    new{key=Guid.NewGuid(),label=$"S26-{second:N}",note="争议期间尝试补录到场"});
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                await Expect(HttpMethod.Post,$"{root}/commerce/occasion-orders/{repairOrder}/settle",buyer,HttpStatusCode.Conflict);
                Assert.AreEqual(baseFee,(await Funds(order)).Residual);
                Assert.AreEqual(repairFee,(await Funds(repairOrder)).Residual);
                await Read(HttpMethod.Post,dispute+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="首检和维修已验收，第二次巡检未收到报告"});
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{order}/evidence",Owner,new{requestId=Guid.NewGuid(),statement="第二次未巡检，同意按成交明细退款"});
                var review=$"{root}/api/occasion-review/{order}/resolve";
                var decision=new{retain=new[]{first},reason="首检及已付维修有验收凭据，漏检原路退款"};
                await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision);
                clock.Set(due.AddSeconds(1));
                await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{retain=new[]{first,second}});
                var result=await Read(HttpMethod.Post,review,Admin,decision);
                Assert.AreEqual(visitFee,result.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(visitFee,result.GetProperty("approvedRefund").GetDecimal());
                refundKey=result.GetProperty("refundKey").GetGuid();
                await wait(async()=>await db.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
                Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,decision)).GetProperty("refundKey").GetGuid());
                Assert.AreEqual("closed",(await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{order}/refund",Admin,new{refundKey})).GetProperty("state").GetString());
            }
            else
            {
                clock.Set(visits[1].startsAt);
                secondHandoff=await CheckIn(second);
                secondWork=Guid.NewGuid();
                await Read(HttpMethod.Post,Seller(second)+"/work",Owner,new{key=secondWork,note="按计划复检，无异常或收费加项"});
                secondProof=await Report(second,"双次巡检完成，第二次温度及运行状态符合约定");
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                clock.Set(due.AddSeconds(1));
                var result=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
                Assert.AreEqual(baseFee,result.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(0m,result.GetProperty("approvedRefund").GetDecimal());
            }
            var monthlyFunds=await Funds(order);
            var repairFunds=await Funds(repairOrder);
            Assert.AreEqual(disputed?visitFee:baseFee,monthlyFunds.Earned);
            Assert.AreEqual(disputed?visitFee:0m,monthlyFunds.Amount??0m);
            Assert.AreEqual(repairFee,repairFunds.Earned);
            Assert.AreEqual(0m,monthlyFunds.Residual);
            Assert.AreEqual(0m,repairFunds.Residual);
            await VerifyGatewayRefundAsync(gateway,monthlyFunds.PaymentKey,order,disputed?visitFee:0m);
            await VerifyGatewayRefundAsync(gateway,repairFunds.PaymentKey,repairOrder,0m);
            var json=JsonSerializer.Serialize(new{category="S26",draftKey,quoteKey,order,repairQuoteKey,repairOrder,charges,period,due,
                visits,firstHandoff,firstWork=work.key,firstProof,secondHandoff,secondWork,secondProof,caseId,refundKey,monthlyFunds,repairFunds},
                new JsonSerializerOptions{WriteIndented=true});
            TestContext.WriteLine(json);
            var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
            if(!string.IsNullOrWhiteSpace(artifacts))
            {
                Directory.CreateDirectory(artifacts);
                await File.WriteAllTextAsync(Path.Combine(artifacts,disputed?"S26-missed-visit-refund.json":"S26-monthly-acceptance.json"),json,Ct);
            }

            string Seller(Guid line)=>$"{root}/api/occasion/orders/{order}/lines/{line}";
            async Task<Guid> CheckIn(Guid line)
            {
                var handoff=Guid.NewGuid();
                await Read(HttpMethod.Post,Seller(line)+"/handoff",Owner,new{key=handoff,label=$"S26-{line:N}",note="现场核对冷藏柜设备及检查清单"});
                await Read(HttpMethod.Post,$"{orderPath}/lines/{line}/handoff/{handoff}/confirm",buyer);
                return handoff;
            }
            async Task<Guid> Report(Guid line,string evidence)
            {
                var proofKey=Guid.NewGuid();
                var path=$"{orderPath}/lines/{line}";
                await Read(HttpMethod.Post,path+"/proof",Owner,new{proofKey,unitsDelivered=1,evidence});
                await Read(HttpMethod.Post,path+"/accept",buyer,new{proofKey});
                return proofKey;
            }
        }

        static string Quote(Guid key)=>$"{root}/commerce/occasion-quotes/{key}";
        Task<ServiceTestPayment> Funds(Guid order)=>db.QuerySingleAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                r.RefundKey,r.Amount,r.FundTransactionId FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@order
            """,new{order});
        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(status,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }
}
