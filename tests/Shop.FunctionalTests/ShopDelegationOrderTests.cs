using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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

    [TestMethod]
    public Task S20ListingTrialChecksOutAndHonorsCustodyOnThreePlatforms()=>VerifyTradeAsync("S20",0,listingTrial:true);

    private async Task VerifyDelegationOrdersAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool listingTrial)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string quotePath=root+"/api/occasion/quotes";
        const decimal basis=100m;
        const decimal waitingFee=10m;
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        Guid? previousMaterial=null;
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

        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        var evidence=new Dictionary<string,object>();
        if(listingTrial)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            var anchor=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
            var plans=new Dictionary<string,DelegationSample>
            {
                ["web"]=await OfferAsync(anchor.AddHours(1),checkQuote:true),
                ["windows"]=await OfferAsync(anchor.AddHours(4),checkQuote:false),
                ["android"]=await OfferAsync(anchor.AddHours(7),checkQuote:false)
            };
            await PlaceThreeOrdersAsync(artifacts!,plans);
            foreach(var (platform,plan) in plans)
            {
                var orderKey=await ReadPlatformOrderAsync(artifacts!,platform,plan);
                var paid=await PayBaseAsync(plan with{OrderKey=orderKey},null);
                evidence[platform]=platform=="android"?await RefundAsync(paid):await CompleteAsync(paid);
                await File.WriteAllTextAsync(Path.Combine(artifacts!,platform+"-processing.json"),
                    JsonSerializer.Serialize(evidence[platform],new JsonSerializerOptions{WriteIndented=true}),Ct);
            }
        }
        else
        {
            evidence["completed"]=await CompleteAsync(await BookAsync(await OfferAsync(clock.GetUtcNow().AddHours(1),checkQuote:true)));
            evidence["unperformed"]=await RefundAsync(await BookAsync(await OfferAsync(clock.GetUtcNow().AddHours(1),checkQuote:false)),withWaitingFee:true);
        }
        if(!string.IsNullOrWhiteSpace(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            await File.WriteAllTextAsync(Path.Combine(artifacts,"S20-transactions.json"),
                JsonSerializer.Serialize(new{category="S20",draftKey,orders=evidence},new JsonSerializerOptions{WriteIndented=true}),Ct);
        }

        async Task<object> CompleteAsync(DelegationSample normal)
        {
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
            var worker=$"/{ServiceFulfillment.DelegationAssignedPath(1,normal.OrderKey)}";
            await Read(HttpMethod.Post,$"{worker}/lines/{normal.LineKey:D}/work",Owner,work);
            var proof=new{proofKey=Guid.NewGuid(),unitsDelivered=1,evidence="窗口签收，已向客户交回回执"};
            await Expect(HttpMethod.Post,Customer(normal)+"/proof",Owner,HttpStatusCode.Conflict,proof);
            await Expect(HttpMethod.Post,Order(normal.OrderKey)+"/settle",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,Customer(normal)+"/proof",Owner,HttpStatusCode.Conflict,
                new{proof.proofKey,proof.unitsDelivered,proof.evidence,receiptReference=Guid.NewGuid().ToString("D")});
            var receiptKey=Guid.NewGuid();
            var receiptBytes=Encoding.UTF8.GetBytes($"模拟受理回执。受理窗口：隔离验证。订单：{normal.OrderKey:D}。无真实个人资料。");
            await Read(HttpMethod.Post,worker+"/delegation-files/receipt",Owner,new{fileKey=receiptKey,mediaType="text/plain",content=receiptBytes});
            var receipt=receiptKey.ToString("D");
            await Read(HttpMethod.Post,Customer(normal)+"/proof",Owner,new{proof.proofKey,proof.unitsDelivered,proof.evidence,receiptReference=receipt});
            await Expect(HttpMethod.Get,Customer(normal)+"/proof",outsider,HttpStatusCode.NotFound);
            Assert.AreEqual(receipt,(await Read(HttpMethod.Get,Customer(normal)+"/proof",buyer)).GetProperty("receiptReference").GetString());
            await CheckFileAsync(BuyerFiles(normal)+"/"+receipt,buyer,receiptBytes);
            await Expect(HttpMethod.Get,BuyerFiles(normal)+"/"+receipt,outsider,HttpStatusCode.NotFound);
            await Read(HttpMethod.Post,Customer(normal)+"/accept",buyer,new{proof.proofKey});
            var ready=await Read(HttpMethod.Get,$"{root}/commerce/orders/{normal.OrderKey:D}/dispute/workspace",buyer);
            Assert.IsTrue(ready.GetProperty("hasVerifiedDelegationReceipt").GetBoolean());
            var settled=await Read(HttpMethod.Post,Order(normal.OrderKey)+"/settle",buyer);
            Assert.AreEqual(basis,settled.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(0m,settled.GetProperty("approvedRefund").GetDecimal());
            var normalFunds=await Funds(normal.OrderKey);
            var extraFunds=await Funds(extraOrderKey);
            Assert.AreEqual(waitingFee,extraFunds.Earned);
            Assert.AreEqual(0m,extraFunds.Prepaid);
            await VerifyGatewayRefundAsync(gateway,normalFunds.PaymentKey,normal.OrderKey,0m);
            await VerifyGatewayRefundAsync(gateway,extraFunds.PaymentKey,extraOrderKey,0m);
            await Expect(HttpMethod.Get,MerchantFiles(normal)+"/"+firstHandoff.MaterialKey,Owner,HttpStatusCode.NotFound);
            return new{normal,material=firstHandoff,receiptKey,receiptSha256=Digest(receiptBytes),proof=proof.proofKey,normalFunds,extraQuote,extraOrderKey,extraFunds};
        }

        async Task<object> RefundAsync(DelegationSample missing,bool withWaitingFee=false)
        {
            clock.Set(missing.StartsAt.AddMinutes(1));
            var secondHandoff=await HandoffAsync(missing);
            Guid? extraOrder=null;
            if(withWaitingFee)
            {
                clock.Set(missing.StartsAt.AddMinutes(16));
                var quote=Guid.NewGuid();
                await Read(HttpMethod.Post,Seller(missing)+"/supplement",Owner,
                    new{quoteKey=quote,amount=waitingFee,waitMinutes=5,terms="受理窗口超时但递交未完成"});
                await Read(HttpMethod.Post,Quote(quote)+"/approve",buyer,new{expectedTotal=waitingFee});
                extraOrder=Guid.NewGuid();
                var extra=await Read(HttpMethod.Post,Quote(quote)+"/checkout",buyer,new{requestId=extraOrder,expectedTotal=waitingFee});
                await pay(extra,extraOrder.Value);
                Assert.IsFalse((await Read(HttpMethod.Get,$"{root}/commerce/orders",buyer)).EnumerateArray()
                    .Single(item=>item.GetProperty("requestId").GetGuid()==extraOrder).GetProperty("hasAfterSale").GetBoolean());
                await Expect(HttpMethod.Get,$"{root}/commerce/orders/{extraOrder:D}/dispute/workspace",buyer,HttpStatusCode.NotFound);
            }
            clock.Set(missing.DueAt.AddSeconds(1));
            await Expect(HttpMethod.Get,MerchantFiles(missing)+"/"+secondHandoff.MaterialKey,Owner,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,Seller(missing)+"/work",Owner,HttpStatusCode.Conflict,new{key=Guid.NewGuid(),note="授权到期后不能补记递交"});
            var disputePath=$"{root}/commerce/orders/{missing.OrderKey:D}/dispute";
            var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="授权期限内未完成递交，也无受理回执"});
            var total=basis+(withWaitingFee?waitingFee:0);
            var held=await Read(HttpMethod.Get,disputePath+"/workspace",buyer);
            Assert.AreEqual(total,held.GetProperty("paid").GetDecimal());
            Assert.AreEqual(total,held.GetProperty("frozen").GetDecimal());
            Assert.AreEqual(basis,(await Funds(missing.OrderKey)).Prepaid);
            var reviewFiles=$"{root}/api/occasion-review/{missing.OrderKey:D}/delegation-files";
            await Expect(HttpMethod.Get,reviewFiles+"/"+secondHandoff.MaterialKey,Admin,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,Order(missing.OrderKey)+"/settle",buyer,HttpStatusCode.Conflict);
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="核对本单，无受理回执"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{missing.OrderKey:D}/evidence",Owner,
                new{requestId=Guid.NewGuid(),statement="确认委托时限内未完成递交"});
            var review=$"{root}/api/occasion-review/{missing.OrderKey:D}";
            await Expect(HttpMethod.Post,review+"/resolve",Admin,HttpStatusCode.Conflict,
                new{retain=new[]{missing.LineKey},reason="无回执的明细不能计入履约"});
            var decision=new{retain=Array.Empty<Guid>(),reason="未完成递交，按实际付款原路退清"};
            var resolution=await Read(HttpMethod.Post,review+"/resolve",Admin,decision);
            Assert.AreEqual(total,resolution.GetProperty("approvedRefund").GetDecimal());
            var refundKey=resolution.GetProperty("refundKey").GetGuid();
            await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
            Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review+"/resolve",Admin,decision)).GetProperty("refundKey").GetGuid());
            var refunded=await Funds(missing.OrderKey);
            Assert.AreEqual(0m,refunded.Earned);
            Assert.AreEqual(0m,refunded.Prepaid);
            await VerifyGatewayRefundAsync(gateway,refunded.PaymentKey,missing.OrderKey,basis);
            if(extraOrder is { } add)
            {
                await wait(async()=>await db.ExecuteScalarAsync<bool>("""
                    SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
                        WHERE o.ShopOrderKey=@add AND r.AppliedAt IS NOT NULL)
                    """,new{add}));
                var extraFunds=await Funds(add);
                Assert.AreEqual(0m,extraFunds.Earned);
                Assert.AreEqual(0m,extraFunds.Prepaid);
                await VerifyGatewayRefundAsync(gateway,extraFunds.PaymentKey,add,waitingFee);
            }
            var closed=await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{missing.OrderKey:D}/refund",Admin,new{refundKey});
            Assert.AreEqual("closed",closed.GetProperty("state").GetString());
            var final=await Read(HttpMethod.Get,disputePath+"/workspace",buyer);
            Assert.AreEqual(0m,final.GetProperty("frozen").GetDecimal());
            Assert.AreEqual(JsonValueKind.String,final.GetProperty("refundedAt").ValueKind);
            var receipts=final.GetProperty("refundReceipts").EnumerateArray().Select(item=>item.GetProperty("amount").GetDecimal()).ToArray();
            CollectionAssert.AreEquivalent(withWaitingFee?new[]{basis,waitingFee}:new[]{basis},receipts);
            var refundCount=await db.ExecuteScalarAsync<int>("""
                SELECT count(*)::int FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@key
                """,new{key=missing.OrderKey});
            Assert.AreEqual(1,refundCount);
            return new{missing,material=secondHandoff,disputeId=dispute.GetProperty("id").GetGuid(),refundKey,refunded,frozen=total,amount=total,refundCount,extraOrder,final,disputeState="closed"};
        }

        async Task<DelegationSample> OfferAsync(DateTimeOffset startsAt,bool checkQuote)
        {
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
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/checkout",buyer,HttpStatusCode.Conflict,new{requestId=Guid.NewGuid(),expectedTotal=basis});
            return new(quoteKey,Guid.Empty,lineKey,startsAt,dueAt);
        }
        async Task<DelegationSample> BookAsync(DelegationSample plan)
        {
            await Read(HttpMethod.Post,Quote(plan.QuoteKey)+"/approve",buyer,new{expectedTotal=basis});
            var booked=plan with{OrderKey=Guid.NewGuid()};
            var order=await Read(HttpMethod.Post,Quote(plan.QuoteKey)+"/checkout",buyer,new{requestId=booked.OrderKey,expectedTotal=basis});
            return await PayBaseAsync(booked,order);
        }
        async Task<DelegationSample> PayBaseAsync(DelegationSample plan,JsonElement? checkout)
        {
            await Expect(HttpMethod.Post,Seller(plan)+"/handoff",Owner,HttpStatusCode.Conflict,
                new{key=Guid.NewGuid(),label="未支付交接",note="未付款不收材料"});
            var pending=checkout??await Read(HttpMethod.Post,$"{root}/commerce/payment/{plan.OrderKey:D}",buyer);
            await pay(pending,plan.OrderKey);
            var ordered=await Read(HttpMethod.Get,Order(plan.OrderKey),buyer);
            Assert.AreEqual(plan.QuoteKey,ordered.GetProperty("quoteKey").GetGuid());
            Assert.AreEqual(plan.LineKey,ordered.GetProperty("lines")[0].GetProperty("lineKey").GetGuid());
            return plan;
        }
        async Task<DelegationMaterial> HandoffAsync(DelegationSample sample)
        {
            var handoff=Guid.NewGuid();
            await Read(HttpMethod.Post,Seller(sample)+"/handoff",Owner,
                new{key=handoff,label=$"MOCK-S20-{sample.OrderKey:N}",note="仅两份模拟申请材料，客户和实际承办人核对"});
            await Expect(HttpMethod.Get,Customer(sample)+"/handoff",outsider,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,$"{Customer(sample)}/handoff/{handoff:D}/confirm",outsider,HttpStatusCode.NotFound);
            var confirm=$"{Customer(sample)}/handoff/{handoff:D}/confirm";
            await Expect(HttpMethod.Post,confirm,buyer,HttpStatusCode.Conflict);
            var materialKey=Guid.NewGuid();
            var content=Encoding.UTF8.GetBytes($"模拟材料包：申请表、备查清单。订单 {sample.OrderKey:D}。无真实个人资料。");
            var material=new{fileKey=materialKey,mediaType="text/plain",content,authorizeWorker=false};
            await Expect(HttpMethod.Post,BuyerFiles(sample)+"/material",buyer,HttpStatusCode.Conflict,material);
            var approved=material with{authorizeWorker=true};
            await Expect(HttpMethod.Post,BuyerFiles(sample)+"/material",outsider,HttpStatusCode.NotFound,approved);
            await Read(HttpMethod.Post,BuyerFiles(sample)+"/material",buyer,approved);
            var buyerRead=$"{BuyerFiles(sample)}/{materialKey:D}";
            var workerRead=$"{MerchantFiles(sample)}/{materialKey:D}";
            await Expect(HttpMethod.Get,buyerRead,outsider,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Get,workerRead,Owner,HttpStatusCode.NotFound);
            await Read(HttpMethod.Post,$"{Customer(sample)}/handoff/{handoff:D}/confirm",buyer);
            if(previousMaterial is {} otherOrderFile)
            {
                await Expect(HttpMethod.Get,$"{BuyerFiles(sample)}/{otherOrderFile:D}",buyer,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,$"{MerchantFiles(sample)}/{otherOrderFile:D}",Owner,HttpStatusCode.NotFound);
            }
            await CheckFileAsync(buyerRead,buyer,content);
            await CheckFileAsync(workerRead,Owner,content);
            var cipher=await db.ExecuteScalarAsync<byte[]>("SELECT ProtectedContent FROM dbo.OccasionDelegationFile WHERE FileKey=@materialKey",new{materialKey});
            Assert.IsFalse(content.AsSpan().SequenceEqual(cipher));
            previousMaterial=materialKey;
            return new(handoff,materialKey,Digest(content));
        }
        async Task CheckFileAsync(string path,Guid actor,byte[] expected)
        {
            using var response=await SendAsync(api,HttpMethod.Get,path,actor);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,path);
            Assert.IsTrue(response.Headers.CacheControl?.NoStore==true);
            CollectionAssert.AreEqual(expected,await response.Content.ReadAsByteArrayAsync(Ct));
        }

        async Task PlaceThreeOrdersAsync(string directory,Dictionary<string,DelegationSample> plans)
        {
            var galleryPath=$"{listing}/galleries/draft/{draftKey}";
            var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var image=gallery.Samples.Single().ImageKey;
            if(!gallery.Images.Any(item=>item.ImageKey==image))
                gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{image}?revision={gallery.Revision}",Owner))
                    .Deserialize<ListingGallery>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,gallery.Images.Select(item=>item.ImageKey).ToArray(),image));
            using var picture=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{image}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,picture.StatusCode);
            var cover=Digest(await picture.Content.ReadAsByteArrayAsync(Ct));
            var revision=draft.GetProperty("revision").GetInt64();
            await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
            {
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code="S20",draftKey,quote=plans["web"].QuoteKey,revision,total=basis,cover,quantity=1})
            },listingWorkspace:true);
            await File.WriteAllTextAsync(Path.Combine(directory,"web-receipts.json"),JsonSerializer.Serialize(new[]{new{code="S20",draftKey,
                templateVersion=template.Version,second=image,trial=new{windows=plans["windows"].QuoteKey,android=plans["android"].QuoteKey}}}),Ct);
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
        }

        async Task<Guid> ReadPlatformOrderAsync(string directory,string platform,DelegationSample plan)
        {
            var path=platform=="web"?Path.Combine(directory,"web","order.json"):Path.Combine(directory,platform,"S20","order.json");
            var order=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path,Ct));
            Assert.AreEqual(draftKey,order.GetProperty("draftKey").GetGuid());
            Assert.AreEqual(basis,order.GetProperty("total").GetDecimal());
            var quote=await Read(HttpMethod.Get,Quote(plan.QuoteKey),buyer);
            Assert.AreEqual(JsonValueKind.String,quote.GetProperty("approvedAt").ValueKind);
            return order.GetProperty("orderKey").GetGuid();
        }

        static string Digest(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
        static string BuyerFiles(DelegationSample sample)=>Order(sample.OrderKey)+"/delegation-files";
        string MerchantFiles(DelegationSample sample)=>$"{root}/api/occasion/orders/{sample.OrderKey:D}/delegation-files";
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
    private sealed record DelegationMaterial(Guid HandoffKey,Guid MaterialKey,string MaterialSha256);
}
