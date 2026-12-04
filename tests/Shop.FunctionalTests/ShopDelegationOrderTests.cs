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
    public Task DelegationS20RequiresAuthorizedHandoffAndReceiptAndRefundsUncompletedWork()=>VerifyTradeAsync("S20",0);

    private async Task VerifyDelegationOrdersAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string quotePath=root+"/api/occasion/quotes";
        const decimal basis=100m;
        const decimal waitingFee=10m;
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code=="S20");
        var fields=template.Fields.Where(f=>f.Required).ToDictionary(f=>f.Key,Sample);
        fields["scope"]="只把模拟申请材料交到指定受理窗口";
        fields["authorization"]="委托编号 MOCK-AUTH-S20。仅代递，禁止代签、改件或代付款。";
        fields["delivery"]="递交并取得回执";
        fields["wait_minutes"]="10";
        fields["base_fee"]="100";
        fields["wait_fee"]="2";
        var draftKey=Guid.NewGuid();
        var draft=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey:D}",Owner,
            new SaveListingEditDraft("S20",template.Version,template.Example,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S20"]=draftKey.ToString("D");

        var normal=await BookAsync(checkQuote:true);
        clock.Set(normal.StartsAt.AddMinutes(1));
        var firstHandoff=await HandoffAsync(normal);
        var extraQuote=Guid.NewGuid();
        var extraOffer=new{quoteKey=extraQuote,amount=waitingFee,waitMinutes=5,terms="受理窗口等候超出已含时长"};
        await Expect(HttpMethod.Post,Seller(normal)+"/supplement",Owner,HttpStatusCode.Conflict,extraOffer);
        clock.Set(normal.StartsAt.AddMinutes(16));
        await Expect(HttpMethod.Post,Seller(normal)+"/supplement",Owner,HttpStatusCode.Conflict,extraOffer with{waitMinutes=6});
        await Expect(HttpMethod.Post,Seller(normal)+"/supplement",Owner,HttpStatusCode.Conflict,extraOffer with{amount=waitingFee+1});
        await Read(HttpMethod.Post,Seller(normal)+"/supplement",Owner,extraOffer);
        var extraOrderKey=Guid.NewGuid();
        var extraRequest=new{requestId=extraOrderKey,expectedTotal=waitingFee};
        await Expect(HttpMethod.Post,Quote(extraQuote)+"/checkout",buyer,HttpStatusCode.Conflict,extraRequest);
        var work=new{key=Guid.NewGuid(),note="仅在授权范围内递交所列材料"};
        await Expect(HttpMethod.Post,Seller(normal)+"/work",Owner,HttpStatusCode.Conflict,work);
        await Read(HttpMethod.Post,Quote(extraQuote)+"/approve",buyer,new{expectedTotal=waitingFee});
        var extra=await Read(HttpMethod.Post,Quote(extraQuote)+"/checkout",buyer,extraRequest);
        await Expect(HttpMethod.Post,Seller(normal)+"/work",Owner,HttpStatusCode.Conflict,work);
        await pay(extra,extraOrderKey);
        await Read(HttpMethod.Post,Seller(normal)+"/work",Owner,work);
        var proof=new{proofKey=Guid.NewGuid(),unitsDelivered=1,evidence="窗口签收，已向客户交回回执"};
        await Expect(HttpMethod.Post,Customer(normal)+"/proof",Owner,HttpStatusCode.Conflict,proof);
        await Expect(HttpMethod.Post,Order(normal.OrderKey)+"/settle",buyer,HttpStatusCode.Conflict);
        const string receipt="MOCK-S20-RECEIPT-01";
        await Read(HttpMethod.Post,Customer(normal)+"/proof",Owner,new{proof.proofKey,proof.unitsDelivered,proof.evidence,receiptReference=receipt});
        await Expect(HttpMethod.Get,Customer(normal)+"/proof",outsider,HttpStatusCode.NotFound);
        Assert.AreEqual(receipt,(await Read(HttpMethod.Get,Customer(normal)+"/proof",buyer)).GetProperty("receiptReference").GetString());
        await Read(HttpMethod.Post,Customer(normal)+"/accept",buyer,new{proof.proofKey});
        var settled=await Read(HttpMethod.Post,Order(normal.OrderKey)+"/settle",buyer);
        Assert.AreEqual(basis,settled.GetProperty("recognizedAmount").GetDecimal());
        Assert.AreEqual(0m,settled.GetProperty("approvedRefund").GetDecimal());
        var normalFunds=await Funds(normal.OrderKey);
        var extraFunds=await Funds(extraOrderKey);
        Assert.AreEqual(waitingFee,extraFunds.Earned);
        Assert.AreEqual(0m,extraFunds.Prepaid);
        await VerifyGatewayRefundAsync(gateway,normalFunds.PaymentKey,normal.OrderKey,0m);
        await VerifyGatewayRefundAsync(gateway,extraFunds.PaymentKey,extraOrderKey,0m);

        var missing=await BookAsync(checkQuote:false);
        clock.Set(missing.StartsAt.AddMinutes(1));
        var secondHandoff=await HandoffAsync(missing);
        clock.Set(missing.DueAt.AddSeconds(1));
        await Expect(HttpMethod.Post,Seller(missing)+"/work",Owner,HttpStatusCode.Conflict,new{key=Guid.NewGuid(),work.note});
        var disputePath=$"{root}/commerce/orders/{missing.OrderKey:D}/dispute";
        var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="授权期限内未完成递交，也无受理回执"});
        Assert.AreEqual(basis,(await Funds(missing.OrderKey)).Prepaid);
        await Expect(HttpMethod.Post,Order(missing.OrderKey)+"/settle",buyer,HttpStatusCode.Conflict);
        await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="核对本单，无受理回执"});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{missing.OrderKey:D}/evidence",Owner,
            new{requestId=Guid.NewGuid(),statement="确认委托时限内未完成递交"});
        var review=$"{root}/api/occasion-review/{missing.OrderKey:D}";
        await Expect(HttpMethod.Post,review+"/resolve",Admin,HttpStatusCode.Conflict,
            new{retain=new[]{missing.LineKey},reason="无回执的明细不能计入履约"});
        var decision=new{retain=Array.Empty<Guid>(),reason="未完成递交，按实际付款原路退清"};
        var resolution=await Read(HttpMethod.Post,review+"/resolve",Admin,decision);
        Assert.AreEqual(basis,resolution.GetProperty("approvedRefund").GetDecimal());
        var refundKey=resolution.GetProperty("refundKey").GetGuid();
        await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review+"/resolve",Admin,decision)).GetProperty("refundKey").GetGuid());
        var refunded=await Funds(missing.OrderKey);
        Assert.AreEqual(0m,refunded.Earned);
        Assert.AreEqual(0m,refunded.Prepaid);
        await VerifyGatewayRefundAsync(gateway,refunded.PaymentKey,missing.OrderKey,basis);
        var closed=await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{missing.OrderKey:D}/refund",Admin,new{refundKey});
        Assert.AreEqual("closed",closed.GetProperty("state").GetString());
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        if(!string.IsNullOrWhiteSpace(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            var evidence=new{category="S20",draftKey,
                completed=new{normal,firstHandoff,receipt,proof=proof.proofKey,normalFunds,extraQuote,extraOrderKey,extraFunds},
                unperformed=new{missing,secondHandoff,disputeId=dispute.GetProperty("id").GetGuid(),refundKey,refunded,amount=basis}};
            await File.WriteAllTextAsync(Path.Combine(artifacts,"S20-transactions.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}),Ct);
        }

        async Task<DelegationSample> BookAsync(bool checkQuote)
        {
            var startsAt=clock.GetUtcNow().AddHours(1);
            var dueAt=startsAt.AddHours(1);
            var quoteKey=Guid.NewGuid();
            var lineKey=Guid.NewGuid();
            var quote=new{quoteKey,category="S20",buyer,title="代递模拟申请材料",location="隔离受理窗口",dueAt,draftKey,
                authorizationUntil=dueAt,lines=new[]{new{lineKey,kind="DelegationReceipt",terms="递交客户核对的材料清单",worker=Owner,startsAt,endsAt=dueAt,units=1,unitPrice=basis}}};
            if(checkQuote) await Expect(HttpMethod.Post,quotePath,Owner,HttpStatusCode.Conflict,quote with{authorizationUntil=startsAt.AddMinutes(1)});
            var quoted=await Read(HttpMethod.Post,quotePath,Owner,quote);
            Assert.Contains("禁止代签",quoted.GetProperty("lines")[0].GetProperty("terms").GetString()??"");
            Assert.Contains("含等候 10 分钟",quoted.GetProperty("lines")[0].GetProperty("terms").GetString()??"");
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",outsider,HttpStatusCode.NotFound,new{expectedTotal=basis});
            await Read(HttpMethod.Post,Quote(quoteKey)+"/approve",buyer,new{expectedTotal=basis});
            var orderKey=Guid.NewGuid();
            var order=await Read(HttpMethod.Post,Quote(quoteKey)+"/checkout",buyer,new{requestId=orderKey,expectedTotal=basis});
            await Expect(HttpMethod.Post,$"{root}/api/occasion/orders/{orderKey:D}/lines/{lineKey:D}/handoff",Owner,HttpStatusCode.Conflict,
                new{key=Guid.NewGuid(),label="未支付交接",note="未付款不收材料"});
            await pay(order,orderKey);
            return new(quoteKey,orderKey,lineKey,startsAt,dueAt);
        }
        async Task<Guid> HandoffAsync(DelegationSample sample)
        {
            var handoff=Guid.NewGuid();
            await Read(HttpMethod.Post,Seller(sample)+"/handoff",Owner,
                new{key=handoff,label=$"MOCK-S20-{sample.OrderKey:N}",note="仅两份模拟申请材料，客户和实际承办人核对"});
            await Expect(HttpMethod.Get,Customer(sample)+"/handoff",outsider,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,$"{Customer(sample)}/handoff/{handoff:D}/confirm",outsider,HttpStatusCode.NotFound);
            await Read(HttpMethod.Post,$"{Customer(sample)}/handoff/{handoff:D}/confirm",buyer);
            return handoff;
        }
        Task<DelegationFunds> Funds(Guid key)=>db.QuerySingleAsync<DelegationFunds>("""
            SELECT p.PaymentKey,o.PrepaidAmount AS Prepaid,
                coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied' WHERE o.ShopOrderKey=@key
            """,new{key});
        static string Quote(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-quotes/{key:D}";
        static string Order(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-orders/{key:D}";
        string Seller(DelegationSample sample)=>$"{root}/api/occasion/orders/{sample.OrderKey:D}/lines/{sample.LineKey:D}";
        static string Customer(DelegationSample sample)=>$"{Order(sample.OrderKey)}/lines/{sample.LineKey:D}";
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

    private sealed record DelegationSample(Guid QuoteKey,Guid OrderKey,Guid LineKey,DateTimeOffset StartsAt,DateTimeOffset DueAt);
    private sealed record DelegationFunds(Guid PaymentKey,decimal Prepaid,decimal Earned);
}
