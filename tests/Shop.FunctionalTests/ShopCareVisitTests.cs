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
    public Task CareVisitsS21ProtectAccessAndRefundTheMissedVisit()=>VerifyTradeAsync("S21",0);

    private async Task VerifyCareVisitsAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string sellerQuotes=root+"/api/occasion/quotes";
        const decimal visitPrice=45m;
        const string address="隔离地址：测试路 21 号";
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var worker=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@worker,'Viewer')",new{worker});
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code=="S21");
        var fields=template.Fields.Where(f=>f.Required).ToDictionary(f=>f.Key,Sample);
        fields["scope"]="为一只猫补充饮水和定量喂食，清洁猫砂，记录现场异常";
        fields["pets"]="1";
        fields["visits"]="2";
        fields["minutes"]="30";
        fields["visit_fee"]="45";
        fields["handover"]="客户核对钥匙交接编号，临时异常须在本单留记录";
        var draftKey=Guid.NewGuid();
        var draft=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey:D}",Owner,
            new SaveListingEditDraft("S21",template.Version,template.Example,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S21"]=draftKey.ToString("D");

        var now=clock.GetUtcNow();
        var first=new VisitSlot(Guid.NewGuid(),now.AddHours(1),now.AddHours(1).AddMinutes(30));
        var second=new VisitSlot(Guid.NewGuid(),now.AddHours(4),now.AddHours(4).AddMinutes(30));
        var due=second.EndsAt.AddHours(1);
        var quoteKey=Guid.NewGuid();
        var keyReference=Guid.NewGuid();
        var lines=new[]{first,second}.Select(visit=>new{lineKey=visit.Key,kind="HomeCareVisit",terms="家庭照护",
            worker,startsAt=visit.StartsAt,endsAt=visit.EndsAt,units=1,unitPrice=visitPrice}).ToArray();
        var proposal=new{quoteKey,category="S21",buyer,title="上门喂猫",location="预约上门",dueAt=due,draftKey,lines,
            careAccess=new{visitAddress=address,keyHandoffReference=keyReference}};
        await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,
            proposal with{lines=new[]{lines[0] with{unitPrice=46m},lines[1]}});
        await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.BadRequest,
            proposal with{lines=new[]{lines[0],lines[1] with{startsAt=first.StartsAt.AddMinutes(5),endsAt=first.EndsAt.AddMinutes(5)}}});
        var quote=await Read(HttpMethod.Post,sellerQuotes,Owner,proposal);
        Assert.AreEqual(90m,quote.GetProperty("total").GetDecimal());
        Assert.AreEqual("上门照护",quote.GetProperty("location").GetString());
        Assert.IsFalse(quote.GetRawText().Contains(keyReference.ToString("D"),StringComparison.Ordinal));
        Assert.IsFalse(quote.TryGetProperty("careAccess",out _));
        var orderKey=Guid.NewGuid();
        var quoteRoute=$"{root}/commerce/occasion-quotes/{quoteKey:D}";
        var orderRoute=$"{root}/commerce/occasion-orders/{orderKey:D}";
        var firstRoute=$"{orderRoute}/lines/{first.Key:D}";
        var secondRoute=$"{orderRoute}/lines/{second.Key:D}";
        var checkout=new{requestId=orderKey,expectedTotal=90m};
        await Expect(HttpMethod.Post,quoteRoute+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
        await Read(HttpMethod.Post,quoteRoute+"/approve",buyer,new{checkout.expectedTotal});
        var order=await Read(HttpMethod.Post,quoteRoute+"/checkout",buyer,checkout);
        await Expect(HttpMethod.Get,firstRoute+"/visit-access",buyer,HttpStatusCode.NotFound);
        await pay(order,orderKey);
        await Expect(HttpMethod.Get,firstRoute+"/visit-access",worker,HttpStatusCode.NotFound);
        Assert.AreEqual(address,(await Read(HttpMethod.Get,firstRoute+"/visit-access",buyer)).GetProperty("visitAddress").GetString());

        clock.Set(first.StartsAt);
        await Expect(HttpMethod.Get,firstRoute+"/visit-access",outsider,HttpStatusCode.NotFound);
        await Expect(HttpMethod.Get,firstRoute+"/visit-access",Owner,HttpStatusCode.NotFound);
        await Expect(HttpMethod.Get,secondRoute+"/visit-access",worker,HttpStatusCode.NotFound);
        var access=await Read(HttpMethod.Get,firstRoute+"/visit-access",worker);
        Assert.AreEqual(address,access.GetProperty("visitAddress").GetString());
        Assert.AreEqual(keyReference,access.GetProperty("keyHandoffReference").GetGuid());
        Assert.AreEqual(fields["scope"],access.GetProperty("careInstructions").GetString());
        var checkIn=new{key=Guid.NewGuid(),label=$"S21-{orderKey:N}-01",note="到达预约地点，核对钥匙交接编号"};
        await Expect(HttpMethod.Post,firstRoute+"/visit-check-in",Owner,HttpStatusCode.NotFound,checkIn);
        await Read(HttpMethod.Post,firstRoute+"/visit-check-in",worker,checkIn);
        var work=new{key=Guid.NewGuid(),note="喂食、补水和清洁猫砂"};
        await Expect(HttpMethod.Post,firstRoute+"/visit-work",worker,HttpStatusCode.Conflict,work);
        await Read(HttpMethod.Post,$"{firstRoute}/handoff/{checkIn.key:D}/confirm",buyer);
        await Read(HttpMethod.Post,firstRoute+"/visit-work",worker,work);
        var proof=new{proofKey=Guid.NewGuid(),unitsDelivered=1,evidence="已完成喂食、补水和猫砂检查",
            incidentNote="饮水碗翻倒，已换水并登记"};
        clock.Set(first.EndsAt.AddMinutes(-1));
        await Expect(HttpMethod.Post,firstRoute+"/proof",worker,HttpStatusCode.Conflict,proof);
        clock.Set(first.EndsAt);
        await Expect(HttpMethod.Get,firstRoute+"/visit-access",worker,HttpStatusCode.NotFound);
        await Read(HttpMethod.Post,firstRoute+"/proof",worker,proof);
        await Expect(HttpMethod.Get,firstRoute+"/proof",outsider,HttpStatusCode.NotFound);
        Assert.AreEqual(proof.incidentNote,(await Read(HttpMethod.Get,firstRoute+"/proof",buyer)).GetProperty("incidentNote").GetString());
        await Read(HttpMethod.Post,firstRoute+"/accept",buyer,new{proof.proofKey});

        clock.Set(second.EndsAt.AddMinutes(1));
        await Expect(HttpMethod.Post,secondRoute+"/visit-check-in",worker,HttpStatusCode.Conflict,
            checkIn with{key=Guid.NewGuid(),label=$"S21-{orderKey:N}-02"});
        var disputePath=$"{root}/commerce/orders/{orderKey:D}/dispute";
        var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="第二次未到访"});
        var frozen=await db.QuerySingleAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
        Assert.AreEqual(visitPrice,frozen);
        await Expect(HttpMethod.Post,orderRoute+"/settle",buyer,HttpStatusCode.Conflict);
        await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="验收首次，第二次超时没有到访"});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey:D}/evidence",Owner,
            new{requestId=Guid.NewGuid(),statement="核对到访记录，第二次未履约"});
        var review=$"{root}/api/occasion-review/{orderKey:D}/resolve";
        var decision=new{retain=new[]{first.Key},reason="首次已验收，漏访一次按实付原路退款"};
        await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision);
        clock.Set(due.AddSeconds(1));
        var resolved=await Read(HttpMethod.Post,review,Admin,decision);
        Assert.AreEqual(visitPrice,resolved.GetProperty("recognizedAmount").GetDecimal());
        Assert.AreEqual(visitPrice,resolved.GetProperty("approvedRefund").GetDecimal());
        var refundKey=resolved.GetProperty("refundKey").GetGuid();
        await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,decision)).GetProperty("refundKey").GetGuid());
        var paymentKey=await db.QuerySingleAsync<Guid>("""
            SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
            WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
            """,new{orderKey});
        await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,visitPrice);
        var closed=await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{orderKey:D}/refund",Admin,new{refundKey});
        Assert.AreEqual("closed",closed.GetProperty("state").GetString());
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        if(!string.IsNullOrWhiteSpace(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            var evidence=new{category="S21",draftKey,quoteKey,orderKey,paymentKey,first,second,handoff=checkIn.key,proof,
                disputeId=dispute.GetProperty("id").GetGuid(),frozen,refundKey,paid=90m,retained=visitPrice,refunded=visitPrice};
            await File.WriteAllTextAsync(Path.Combine(artifacts,"S21-transaction.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}),Ct);
        }

        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(status,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
        }
    }

    private sealed record VisitSlot(Guid Key,DateTimeOffset StartsAt,DateTimeOffset EndsAt);
}
