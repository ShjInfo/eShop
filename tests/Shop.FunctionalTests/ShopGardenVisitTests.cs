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
    public Task GardenVisitsS24ReschedulesWithoutRepricingAndRefundsUnusedShares()=>VerifyTradeAsync("S24",0);

    private async Task VerifyGardenVisitsAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string quotes=root+"/api/occasion/quotes";
        const decimal total=399.99m;
        const decimal ordinary=99.99m;
        const decimal remainder=100.02m;
        const decimal earned=199.98m;
        const decimal expectedRefund=200.01m;
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code=="S24");
        var fields=template.Fields.Where(field=>field.Required).ToDictionary(field=>field.Key,Sample);
        fields["description"]="四次上门园艺养护";
        fields["scope"]="模拟花圃修剪、除草、清理落叶";
        fields["visits"]="4";
        fields["minutes"]="45";
        fields["valid_days"]="10";
        fields["package_fee"]="399.99";
        fields["allocation"]="按次均摊到分，尾差计入原第四次";
        fields["cancel"]="到期未用按成交分摊原路退款";
        var draftKey=Guid.NewGuid();
        var draftPath=$"{listing}/drafts/{draftKey}";
        var draft=await Read(HttpMethod.Put,draftPath,Owner,new SaveListingEditDraft("S24",template.Version,template.Example,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength(),draft.GetProperty("missingFields").ToString());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S24"]=draftKey.ToString("D");
        var now=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        var due=now.AddDays(10);
        var lines=new[]{1,3,5,6}.Select((day,index)=>new{lineKey=Guid.NewGuid(),kind="GardenVisit",terms="修剪及除草",
            worker=Owner,startsAt=now.AddDays(day),endsAt=now.AddDays(day).AddMinutes(45),units=1,unitPrice=index==3?remainder:ordinary}).ToArray();
        var quoteKey=Guid.NewGuid();
        var orderKey=Guid.NewGuid();
        var offer=new{quoteKey,category="S24",buyer,title=template.Example,location="隔离花圃",dueAt=due,draftKey,lines};
        var quotePath=$"{root}/commerce/occasion-quotes/{quoteKey}";
        var orderPath=$"{root}/commerce/occasion-orders/{orderKey}";
        await Expect(HttpMethod.Post,quotes,Owner,HttpStatusCode.NotFound,offer with{draftKey=Guid.NewGuid()});
        await Expect(HttpMethod.Post,quotes,Owner,HttpStatusCode.Conflict,offer with{lines=lines[..3]});
        await Expect(HttpMethod.Post,quotes,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{lines[0] with{unitPrice=remainder},lines[1],lines[2],lines[3] with{unitPrice=ordinary}}});
        var quote=await Read(HttpMethod.Post,quotes,Owner,offer);
        Assert.AreEqual(total,quote.GetProperty("total").GetDecimal());
        var checkout=new{requestId=orderKey,expectedTotal=total};
        await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
        await Expect(HttpMethod.Post,quotePath+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=400m});
        await Read(HttpMethod.Post,quotePath+"/approve",buyer,new{expectedTotal=total});
        await pay(await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout),orderKey);

        fields["package_fee"]="888.00";
        await Read(HttpMethod.Put,draftPath,Owner,new SaveListingEditDraft("S24",template.Version,template.Example,fields,draft.GetProperty("revision").GetInt64()));
        var changed=lines[2];
        var newStart=now.AddDays(7);
        var changeKey=Guid.NewGuid();
        var change=new{changeKey,startsAt=newStart,endsAt=newStart.AddMinutes(45)};
        var proposedPath=Seller(changed.lineKey)+"/garden-reschedule";
        var decisionPath=$"{orderPath}/garden-reschedules/{changeKey}";
        await Expect(HttpMethod.Post,proposedPath,Owner,HttpStatusCode.Conflict,change with{startsAt=lines[3].startsAt,endsAt=lines[3].endsAt});
        await Expect(HttpMethod.Post,proposedPath,Owner,HttpStatusCode.Conflict,change with{startsAt=due,endsAt=due.AddMinutes(45)});
        var proposed=await Read(HttpMethod.Post,proposedPath,Owner,change);
        Assert.AreEqual(JsonValueKind.Null,proposed.GetProperty("accepted").ValueKind);
        Assert.AreEqual(changed.startsAt,(await Visit(changed.lineKey)).GetProperty("startsAt").GetDateTimeOffset());
        await Expect(HttpMethod.Get,decisionPath,outsider,HttpStatusCode.NotFound);
        await Expect(HttpMethod.Post,decisionPath,outsider,HttpStatusCode.NotFound,new{accepted=true});
        var decided=await Read(HttpMethod.Post,decisionPath,buyer,new{accepted=true});
        Assert.IsTrue(decided.GetProperty("accepted").GetBoolean());
        Assert.IsTrue((await Read(HttpMethod.Post,decisionPath,buyer,new{accepted=true})).GetProperty("accepted").GetBoolean());
        var moved=await Visit(changed.lineKey);
        Assert.AreEqual(newStart,moved.GetProperty("startsAt").GetDateTimeOffset());
        Assert.AreEqual(ordinary,moved.GetProperty("unitPrice").GetDecimal());
        Assert.AreEqual(remainder,(await Visit(lines[3].lineKey)).GetProperty("unitPrice").GetDecimal());
        Assert.AreEqual(changed.startsAt,(await Read(HttpMethod.Get,quotePath,buyer)).GetProperty("lines")[2].GetProperty("startsAt").GetDateTimeOffset());

        var first=await CompleteVisit(lines[0].lineKey,lines[0].startsAt);
        clock.Set(changed.startsAt);
        await Expect(HttpMethod.Post,Seller(changed.lineKey)+"/handoff",Owner,HttpStatusCode.Conflict,
            new{key=Guid.NewGuid(),label="旧档期尝试签到",note="尚未到新档期"});
        var third=await CompleteVisit(changed.lineKey,newStart);
        await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
        Assert.AreEqual(expectedRefund,await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey}));
        clock.Set(due.AddSeconds(1));
        var result=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
        var refundKey=result.GetProperty("refundKey").GetGuid();
        Assert.AreEqual(earned,result.GetProperty("recognizedAmount").GetDecimal());
        Assert.AreEqual(expectedRefund,result.GetProperty("approvedRefund").GetDecimal());
        await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,orderPath+"/settle",buyer)).GetProperty("refundKey").GetGuid());
        var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                r.RefundKey,r.Amount,r.FundTransactionId FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
            """,new{orderKey});
        Assert.AreEqual(total,funds.Paid);
        Assert.AreEqual(earned,funds.Earned);
        Assert.AreEqual(expectedRefund,funds.Amount);
        Assert.AreEqual(0m,funds.Residual);
        await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,orderKey,expectedRefund);
        var receipt=new{category="S24",draftKey,quoteKey,orderKey,originalSchedule=lines,change=decided,accepted=new[]{first,third},
            unused=new[]{new{lines[1].lineKey,share=ordinary},new{lines[3].lineKey,share=remainder}},deadline=due,funds};
        var json=JsonSerializer.Serialize(receipt,new JsonSerializerOptions{WriteIndented=true});
        TestContext.WriteLine(json);
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        if(!string.IsNullOrWhiteSpace(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            await File.WriteAllTextAsync(Path.Combine(artifacts,"S24-transaction.json"),json,Ct);
        }

        async Task<object> CompleteVisit(Guid lineKey,DateTimeOffset slot)
        {
            clock.Set(slot);
            var handoff=Guid.NewGuid();
            var work=Guid.NewGuid();
            var proof=Guid.NewGuid();
            var linePath=$"{orderPath}/lines/{lineKey}";
            await Read(HttpMethod.Post,Seller(lineKey)+"/handoff",Owner,new{key=handoff,label=$"S24-{lineKey:N}",note="双方核对花圃和约定养护范围"});
            await Read(HttpMethod.Post,$"{linePath}/handoff/{handoff}/confirm",buyer);
            await Read(HttpMethod.Post,Seller(lineKey)+"/work",Owner,new{key=work,note="完成修剪、除草及落叶清理"});
            var proofInput=new{proofKey=proof,unitsDelivered=1,evidence="隔离验收报告：按本次清单完成养护"};
            await Expect(HttpMethod.Post,linePath+"/proof",Owner,HttpStatusCode.Conflict,proofInput);
            clock.Set(slot.AddMinutes(45));
            await Read(HttpMethod.Post,linePath+"/proof",Owner,proofInput);
            await Expect(HttpMethod.Post,linePath+"/proof",Owner,HttpStatusCode.Conflict,proofInput with{proofKey=Guid.NewGuid()});
            await Task.WhenAll(Read(HttpMethod.Post,linePath+"/accept",buyer,new{proofKey=proof}),
                Read(HttpMethod.Post,linePath+"/accept",buyer,new{proofKey=proof}));
            return new{lineKey,slot,handoff,work,proof};
        }

        string Seller(Guid lineKey)=>$"{root}/api/occasion/orders/{orderKey}/lines/{lineKey}";
        async Task<JsonElement> Visit(Guid lineKey)=>(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("lines").EnumerateArray()
            .Single(line=>line.GetProperty("lineKey").GetGuid()==lineKey);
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
