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
    public Task BoardingS27VerifiesCustodyAndRefundsUnservedDaysBeforeExpiry()=>VerifyTradeAsync("S27",0);

    private async Task VerifyBoardingAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string sellerQuotes=root+"/api/occasion/quotes";
        const decimal rate=80.01m;
        const decimal total=320.04m;
        const decimal earned=160.02m;
        const decimal expectedRefund=160.02m;
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code=="S27");
        var fields=template.Fields.Where(field=>field.Required).ToDictionary(field=>field.Key,Sample);
        fields["description"]="一只猫的四天寄养";
        fields["scope"]="对授权标记对应的一只猫提供寄养、定量喂食和清洁";
        fields["authorization"]="仅交本订单承办人员照护，归还本单客户";
        fields["days"]="4";
        fields["daily_fee"]="80.01";
        fields["review_days"]="1";
        fields["handover"]="接收核对宠物标记、原有状况和随身用品，归还仍按原清单验收";
        fields["cancel"]="记录提前归还时间，只结算完整且核对的寄养日";
        var draftKey=Guid.NewGuid();
        var draft=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey}",Owner,new SaveListingEditDraft("S27",template.Version,"四天猫咪寄养",fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength(),draft.GetProperty("missingFields").ToString());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S27"]=draftKey.ToString("D");
        await Verify(disputed:false);
        await Verify(disputed:true);

        async Task Verify(bool disputed)
        {
            var start=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds()).AddDays(1);
            var due=start.AddDays(4);
            var days=Enumerable.Range(0,4).Select(day=>new{lineKey=Guid.NewGuid(),kind="BoardingDay",terms="同一只猫的完整照护日",
                worker=Owner,startsAt=start.AddDays(day),endsAt=start.AddDays(day+1),units=1,unitPrice=rate}).ToArray();
            var quoteKey=Guid.NewGuid();
            var orderKey=Guid.NewGuid();
            var quotePath=$"{root}/commerce/occasion-quotes/{quoteKey}";
            var orderPath=$"{root}/commerce/occasion-orders/{orderKey}";
            var boarding=orderPath+"/boarding";
            var offer=new{quoteKey,category="S27",buyer,title="四天猫咪寄养",location="隔离寄养门店",dueAt=due,draftKey,lines=days};
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.NotFound,offer with{draftKey=Guid.NewGuid()});
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=days[..3]});
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{days[0] with{unitPrice=rate+1},days[1],days[2],days[3]}});
            Assert.AreEqual(total,(await Read(HttpMethod.Post,sellerQuotes,Owner,offer)).GetProperty("total").GetDecimal());
            var checkout=new{requestId=orderKey,expectedTotal=total};
            await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
            await Read(HttpMethod.Post,quotePath+"/approve",buyer,new{expectedTotal=total});
            await pay(await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout),orderKey);

            var petKey=Guid.NewGuid();
            var authority=new{authorizationKey=Guid.NewGuid(),petKey,scope="授权该店承办人在约定寄养期照护本猫，只向本单客户交还",authorizedUntil=due};
            var intake=new{key=Guid.NewGuid(),petKey,condition="右耳原有小缺口，精神正常，交接蓝色航空箱和一袋猫粮",evidenceKey=Guid.NewGuid()};
            clock.Set(start.AddMinutes(-10));
            await Expect(HttpMethod.Post,boarding+"/intake",Owner,HttpStatusCode.Conflict,intake);
            await Expect(HttpMethod.Post,boarding+"/authorization",Owner,HttpStatusCode.NotFound,authority);
            await Expect(HttpMethod.Post,boarding+"/authorization",buyer,HttpStatusCode.Conflict,authority with{authorizedUntil=due.AddDays(-1)});
            await Read(HttpMethod.Post,boarding+"/authorization",buyer,authority);
            await Expect(HttpMethod.Get,boarding,outsider,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,boarding+"/intake",Owner,HttpStatusCode.Conflict,intake with{petKey=Guid.NewGuid()});
            await Read(HttpMethod.Post,boarding+"/intake",Owner,intake);
            var inspection=await Read(HttpMethod.Get,boarding,buyer);
            Assert.AreEqual(intake.condition,inspection.GetProperty("intakeCondition").GetString());
            Assert.AreEqual(intake.evidenceKey,inspection.GetProperty("intakeEvidenceKey").GetGuid());
            await Expect(HttpMethod.Post,$"{boarding}/intake/{intake.key}/confirm",Owner,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,$"{boarding}/intake/{Guid.NewGuid()}/confirm",buyer,HttpStatusCode.Conflict);
            await Read(HttpMethod.Post,$"{boarding}/intake/{intake.key}/confirm",buyer);
            await Expect(HttpMethod.Post,$"{boarding}/days/{days[0].lineKey}",Owner,HttpStatusCode.Conflict,Daily());

            clock.Set(days[0].endsAt);
            var first=await Report(days[0].lineKey,accept:true);
            Assert.AreEqual(total,(await Funds(orderKey)).Residual);
            Guid? caseId=null;
            var dispute=$"{root}/commerce/orders/{orderKey}/dispute";
            var review=$"{root}/api/occasion-review/{orderKey}";
            if(disputed)
            {
                await Expect(HttpMethod.Get,review+"/boarding",Admin,HttpStatusCode.NotFound);
                caseId=(await Read(HttpMethod.Post,dispute,buyer,new{reason="待核对提前归还状态与第二日照护记录"})).GetProperty("id").GetGuid();
            }

            clock.Set(days[1].endsAt);
            var second=await Report(days[1].lineKey,accept:!disputed);
            if(disputed) await Expect(HttpMethod.Post,$"{orderPath}/lines/{days[1].lineKey}/accept",buyer,HttpStatusCode.Conflict,
                new{proofKey=second.GetProperty("proofKey").GetGuid()});
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            clock.Set(days[1].endsAt.AddHours(3));
            var returned=new{key=Guid.NewGuid(),petKey,condition="标记吻合，右耳原有小缺口无变化，航空箱及剩余猫粮已归还",evidenceKey=Guid.NewGuid()};
            await Expect(HttpMethod.Post,boarding+"/return",Owner,HttpStatusCode.Conflict,returned with{petKey=Guid.NewGuid()});
            await Read(HttpMethod.Post,boarding+"/return",Owner,returned);
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,$"{boarding}/return/{returned.key}/confirm",Owner,HttpStatusCode.NotFound);
            var checkedReturn=await Read(HttpMethod.Post,$"{boarding}/return/{returned.key}/confirm",buyer);
            Assert.AreEqual(returned.condition,checkedReturn.GetProperty("returnCondition").GetString());
            Assert.AreEqual(returned.evidenceKey,checkedReturn.GetProperty("returnEvidenceKey").GetGuid());
            // A completed clock interval after return cannot be converted into a paid care day.
            clock.Set(days[2].endsAt);
            await Expect(HttpMethod.Post,$"{boarding}/days/{days[2].lineKey}",Owner,HttpStatusCode.Conflict,Daily());

            var frozen=(await Funds(orderKey)).Residual;
            Assert.AreEqual(total,frozen);
            JsonElement settlement;
            if(disputed)
            {
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                Assert.AreEqual(returned.key,(await Read(HttpMethod.Get,review+"/boarding",Admin)).GetProperty("returnKey").GetGuid());
                await Read(HttpMethod.Post,dispute+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="已接回宠物，确认收到两日记录，第三日不足完整日"});
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,new{requestId=Guid.NewGuid(),statement="提交原状及归还对照，按两日结算"});
                var decision=new{retain=new[]{days[0].lineKey,days[1].lineKey},reason="核对照护报告和双方归还凭据，按完成的两日结算"};
                await Expect(HttpMethod.Post,review+"/resolve",Admin,HttpStatusCode.Conflict,decision with{retain=new[]{days[2].lineKey}});
                settlement=await Read(HttpMethod.Post,review+"/resolve",Admin,decision);
                await WaitForRefund(settlement);
                Assert.AreEqual(settlement.GetProperty("refundKey").GetGuid(),
                    (await Read(HttpMethod.Post,review+"/resolve",Admin,decision)).GetProperty("refundKey").GetGuid());
                Assert.AreEqual("closed",(await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{orderKey}/refund",Admin,
                    new{refundKey=settlement.GetProperty("refundKey").GetGuid()})).GetProperty("state").GetString());
            }
            else
            {
                settlement=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
                await WaitForRefund(settlement);
                Assert.AreEqual(settlement.GetProperty("refundKey").GetGuid(),
                    (await Read(HttpMethod.Post,orderPath+"/settle",buyer)).GetProperty("refundKey").GetGuid());
            }
            Assert.AreEqual(earned,settlement.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(expectedRefund,settlement.GetProperty("approvedRefund").GetDecimal());
            var funds=await Funds(orderKey);
            Assert.AreEqual(total,funds.Paid);
            Assert.AreEqual(earned,funds.Earned);
            Assert.AreEqual(expectedRefund,funds.Amount);
            Assert.AreEqual(0m,funds.Residual);
            await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,orderKey,expectedRefund);
            var json=JsonSerializer.Serialize(new{category="S27",draftKey,quoteKey,orderKey,days,authority,first,second,
                custody=checkedReturn,frozen,caseId,settlement,funds},new JsonSerializerOptions{WriteIndented=true});
            TestContext.WriteLine(json);
            var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
            if(!string.IsNullOrWhiteSpace(artifacts))
            {
                Directory.CreateDirectory(artifacts);
                await File.WriteAllTextAsync(Path.Combine(artifacts,disputed?"S27-dispute-refund.json":"S27-early-return.json"),json,Ct);
            }

            async Task<JsonElement> Report(Guid line,bool accept)
            {
                var daily=Daily();
                await Read(HttpMethod.Post,$"{boarding}/days/{line}",Owner,daily);
                await Expect(HttpMethod.Post,$"{boarding}/days/{line}",Owner,HttpStatusCode.Conflict,daily);
                var path=$"{orderPath}/lines/{line}";
                if(accept) await Read(HttpMethod.Post,path+"/accept",buyer,new{daily.ProofKey});
                return await Read(HttpMethod.Get,path+"/proof",buyer);
            }
        }

        async Task WaitForRefund(JsonElement settlement)
        {
            var refundKey=settlement.GetProperty("refundKey").GetGuid();
            await wait(async()=>await db.ExecuteScalarAsync<bool>(
                "SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
        }
        static BoardingDailyTestInput Daily()=>new(Guid.NewGuid(),"定量供应猫粮和饮用水","清洁猫砂及休息区",
            "进食、活动与入店对照无变化",Guid.NewGuid());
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

    private sealed record BoardingDailyTestInput(Guid ProofKey,string Feeding,string Care,string Condition,Guid EvidenceKey);
}
