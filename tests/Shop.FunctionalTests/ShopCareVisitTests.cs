using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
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

    [TestMethod]
    public Task S21ListingTrialChecksOutAndVerifiesCareVisitsOnThreePlatforms()=>VerifyTradeAsync("S21",0,listingTrial:true);

    [TestMethod]
    public Task CareS21FulfillmentScreensEnforceAccessAndRefundOnThreePlatforms() =>
        VerifyTradeAsync("S21", 0, listingTrial: true, fulfillmentUi: true);

    [TestMethod]
    public Task CareS21AfterSaleOnThreePlatforms() =>
        VerifyTradeAsync("S21", 0, listingTrial: true, fulfillmentUi: true, afterSaleScreens: true);

    private async Task VerifyCareVisitsAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool listingTrial,string? fulfillmentClockKey,bool afterSaleScreens)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string sellerQuotes=root+"/api/occasion/quotes";
        const decimal visitPrice=45m;
        const string address="隔离地址：测试路 21 号";
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var worker=fulfillmentClockKey is null ? Guid.NewGuid() : actors["careworker"].Person;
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

        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        var plans=new Dictionary<string,CareSample>();
        var now=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        if(listingTrial)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            plans["web"]=await OfferAsync(now);
            plans["windows"]=await OfferAsync(now.AddHours(6));
            plans["android"]=await OfferAsync(now.AddHours(12));
            await PlaceThreeOrdersAsync(artifacts!,plans);
            var repriced=new Dictionary<string,string>(fields){["visit_fee"]="50"};
            var revision=draft.GetProperty("revision").GetInt64();
            var updated=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey:D}",Owner,
                new SaveListingEditDraft("S21",template.Version,template.Example,repriced,revision));
            Assert.IsTrue(updated.GetProperty("revision").GetInt64()>revision);
        }
        else
            plans["backend"]=await OfferAsync(now);

        var orders=new Dictionary<string,object>();
        foreach(var (platform,plan) in plans)
        {
            var evidence=await FulfillAsync(platform,plan);
            orders[platform]=evidence;
            if(listingTrial) await WriteAsync(Path.Combine(artifacts!,platform+"-processing.json"),evidence);
        }
        if(!string.IsNullOrWhiteSpace(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            if(listingTrial) await WriteAsync(Path.Combine(artifacts,"S21-transactions.json"),new{category="S21",draftKey,orders});
            else await WriteAsync(Path.Combine(artifacts,"S21-transaction.json"),orders["backend"]);
        }

        async Task PlaceThreeOrdersAsync(string directory,Dictionary<string,CareSample> samples)
        {
            var galleryPath=$"{listing}/galleries/draft/{draftKey:D}";
            var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var image=gallery.Samples.Single().ImageKey;
            gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{image:D}?revision={gallery.Revision}",Owner))
                .Deserialize<ListingGallery>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,gallery.Images.Select(item=>item.ImageKey).ToArray(),image));
            using var picture=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{image:D}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,picture.StatusCode);
            var cover=Convert.ToHexStringLower(SHA256.HashData(await picture.Content.ReadAsByteArrayAsync(Ct)));
            var revision=draft.GetProperty("revision").GetInt64();
            await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
            {
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code="S21",draftKey,quote=samples["web"].QuoteKey,revision,total=2*visitPrice,cover,quantity=1})
            },listingWorkspace:true);
            await WriteAsync(Path.Combine(directory,"web-receipts.json"),new[]{new{code="S21",draftKey,
                templateVersion=template.Version,second=image,trial=new{windows=samples["windows"].QuoteKey,android=samples["android"].QuoteKey}}});
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
        }

        async Task<CareSample> OfferAsync(DateTimeOffset now)
        {
            var first=new VisitSlot(Guid.NewGuid(),now.AddHours(1),now.AddHours(1).AddMinutes(30));
            var second=new VisitSlot(Guid.NewGuid(),now.AddHours(4),now.AddHours(4).AddMinutes(30));
            var due=second.EndsAt.AddHours(1);
            var quoteKey=Guid.NewGuid();
            var keyReference=Guid.NewGuid();
            var lines=new[]{first,second}.Select(visit=>new{lineKey=visit.Key,kind="HomeCareVisit",terms="家庭照护",
                worker,startsAt=visit.StartsAt,endsAt=visit.EndsAt,units=1,unitPrice=visitPrice}).ToArray();
            var proposal=new{quoteKey,category="S21",buyer,title="上门喂猫",location="预约上门",dueAt=due,draftKey,lines,
                careAccess=new{visitAddress=address,keyHandoffReference=keyReference}};
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,proposal with{careAccess=null});
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,
                proposal with{lines=new[]{lines[0] with{unitPrice=46m},lines[1]}});
            await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.BadRequest,
                proposal with{lines=new[]{lines[0],lines[1] with{startsAt=first.StartsAt.AddMinutes(5),endsAt=first.EndsAt.AddMinutes(5)}}});
            var quote=await Read(HttpMethod.Post,sellerQuotes,Owner,proposal);
            Assert.AreEqual(90m,quote.GetProperty("total").GetDecimal());
            Assert.AreEqual("上门照护",quote.GetProperty("location").GetString());
            PrivateFieldsOmitted(quote,keyReference);
            return new(quoteKey,first,second,due,keyReference);
        }

        async Task<object> FulfillAsync(string platform,CareSample plan)
        {
            var (quoteKey,first,second,due,keyReference)=plan;
            var orderKey=Guid.NewGuid();
            var quoteRoute=$"{root}/commerce/occasion-quotes/{quoteKey:D}";
            var randomOrder=new{requestId=Guid.NewGuid(),expectedTotal=2*visitPrice};
            await Expect(HttpMethod.Post,quoteRoute+"/checkout",outsider,HttpStatusCode.NotFound,randomOrder);
            JsonElement pending;
            if(listingTrial)
            {
                var path=platform=="web"?Path.Combine(artifacts!,"web","order.json"):Path.Combine(artifacts!,platform,"S21","order.json");
                var placed=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path,Ct));
                Assert.AreEqual(draftKey,placed.GetProperty("draftKey").GetGuid());
                Assert.AreEqual(2*visitPrice,placed.GetProperty("total").GetDecimal());
                orderKey=placed.GetProperty("orderKey").GetGuid();
                var approved=await Read(HttpMethod.Get,quoteRoute,buyer);
                Assert.AreEqual(JsonValueKind.String,approved.GetProperty("approvedAt").ValueKind);
                PrivateFieldsOmitted(approved,keyReference);
                pending=await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer);
            }
            else
            {
                var checkout=new{requestId=orderKey,expectedTotal=2*visitPrice};
                await Expect(HttpMethod.Post,quoteRoute+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
                await Read(HttpMethod.Post,quoteRoute+"/approve",buyer,new{checkout.expectedTotal});
                pending=await Read(HttpMethod.Post,quoteRoute+"/checkout",buyer,checkout);
            }
            var orderRoute=$"{root}/commerce/occasion-orders/{orderKey:D}";
            var firstRoute=$"{orderRoute}/lines/{first.Key:D}";
            var secondRoute=$"{orderRoute}/lines/{second.Key:D}";
            PrivateFieldsOmitted(pending,keyReference);
            await Expect(HttpMethod.Get,firstRoute+"/visit-access",buyer,HttpStatusCode.NotFound);
            await pay(pending,orderKey);
            var ordered=await Read(HttpMethod.Get,orderRoute,buyer);
            PrivateFieldsOmitted(ordered,keyReference);
            Assert.AreEqual(quoteKey,ordered.GetProperty("quoteKey").GetGuid());
            var allocations=(await db.QueryAsync<VisitAllocation>("""
                SELECT l.LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrder o JOIN dbo.OccasionOrderLine l ON l.OrderId=o.Id
                JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey})).ToDictionary(x=>x.LineKey,x=>x.Amount);
            Assert.AreEqual(2,allocations.Count);
            Assert.AreEqual(visitPrice,allocations[first.Key]);
            Assert.AreEqual(visitPrice,allocations[second.Key]);
            await Expect(HttpMethod.Get,firstRoute+"/visit-access",worker,HttpStatusCode.NotFound);
            Assert.AreEqual(address,(await Read(HttpMethod.Get,firstRoute+"/visit-access",buyer)).GetProperty("visitAddress").GetString());

            var firstVisit=fulfillmentClockKey is null ? await CompleteVisitAsync(first,firstRoute,1) : await CompleteOnScreenAsync();
            if (afterSaleScreens)
            {
                var disputeRoot=$"{root}/commerce/orders/{orderKey:D}/dispute";
                var workspace=$"{disputeRoot}/workspace";
                var snapshot=await Read(HttpMethod.Get,workspace,buyer);
                PrivateFieldsOmitted(snapshot,keyReference);
                Assert.IsTrue(snapshot.GetProperty("closed").GetBoolean());
                Assert.AreEqual(0m,snapshot.GetProperty("frozen").GetDecimal());
                Assert.AreEqual(visitPrice,snapshot.GetProperty("approvedRefund").GetDecimal());
                Assert.AreEqual(JsonValueKind.String,snapshot.GetProperty("refundedAt").ValueKind);
                CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},snapshot.GetProperty("evidence").EnumerateArray()
                    .Select(item=>item.GetProperty("party").GetString()).ToArray());
                await Expect(HttpMethod.Get,workspace,outsider,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,$"{root}/api/order-dispute-review/{orderKey:D}/workspace",Owner,HttpStatusCode.Forbidden);
                var originalPayment=await PaymentKeyAsync(orderKey);
                var postedRefund=snapshot.GetProperty("refundKey").GetGuid();
                await VerifyGatewayRefundAsync(gateway,originalPayment,orderKey,visitPrice);
                var postedAmounts=(await db.QueryAsync<decimal>("""
                    SELECT r.Amount FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                    WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey})).ToArray();
                CollectionAssert.AreEqual(new[]{visitPrice},postedAmounts);
                var uiChecks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(
                    Path.Combine(artifacts!,platform,"fulfillment",platform=="web"?"S21":Path.Combine(platform,"S21"),"after-sale-checks.json"),Ct));
                Assert.AreEqual(postedRefund,uiChecks.GetProperty("refundKey").GetGuid());
                return new{quoteKey,orderKey,paymentKey=originalPayment,paid=2*visitPrice,allocations,firstVisit,
                    missedVisit=second,reviewDue=due,frozen=visitPrice,refundKey=postedRefund,refundCount=postedAmounts.Length,
                    retained=visitPrice,refunded=visitPrice,snapshot,uiChecks};
            }
            if(fulfillmentClockKey is null && platform is ("web" or "windows"))
            {
                await Expect(HttpMethod.Post,orderRoute+"/settle",buyer,HttpStatusCode.Conflict);
                var secondVisit=await CompleteVisitAsync(second,secondRoute,2);
                var settled=await Read(HttpMethod.Post,orderRoute+"/settle",buyer);
                Assert.AreEqual(2*visitPrice,settled.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(0m,settled.GetProperty("approvedRefund").GetDecimal());
                var normalPayment=await PaymentKeyAsync(orderKey);
                await VerifyGatewayRefundAsync(gateway,normalPayment,orderKey,0m);
                return new{quoteKey,orderKey,paymentKey=normalPayment,paid=2*visitPrice,allocations,firstVisit,secondVisit,
                    retained=2*visitPrice,refunded=0m};
            }

            clock.Set(second.EndsAt.AddMinutes(1));
            var lateCheckIn=new{key=Guid.NewGuid(),label=$"S21-{orderKey:N}-02",note="超时登记"};
            await Expect(HttpMethod.Post,secondRoute+"/visit-check-in",worker,HttpStatusCode.Conflict,lateCheckIn);
            var disputePath=$"{root}/commerce/orders/{orderKey:D}/dispute";
            var workspacePath=$"{disputePath}/workspace";
            var available=await Read(HttpMethod.Get,workspacePath,buyer);
            Assert.IsTrue(available.GetProperty("canOpen").GetBoolean());
            PrivateFieldsOmitted(available,keyReference);
            var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="第二次未到访"});
            var frozen=await db.QuerySingleAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
            Assert.AreEqual(allocations[second.Key],frozen);
            var buyerFrozen=await Read(HttpMethod.Get,workspacePath,buyer);
            Assert.AreEqual(frozen,buyerFrozen.GetProperty("frozen").GetDecimal());
            Assert.AreEqual(JsonValueKind.Null,buyerFrozen.GetProperty("refundedAt").ValueKind);
            await Expect(HttpMethod.Get,workspacePath,outsider,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,orderRoute+"/settle",buyer,HttpStatusCode.Conflict);
            var paymentKey=await PaymentKeyAsync(orderKey);
            await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,0m);
            var buyerEvidence=Guid.NewGuid();
            var merchantEvidence=Guid.NewGuid();
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=buyerEvidence,statement="验收首次，第二次超时未到访"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey:D}/evidence",Owner,
                new{requestId=merchantEvidence,statement="核对到访记录，第二次未履约"});
            var merchantWorkspace=await Read(HttpMethod.Get,$"{root}/api/order-disputes/{orderKey:D}/workspace",Owner);
            Assert.AreEqual(2,merchantWorkspace.GetProperty("evidence").GetArrayLength());
            PrivateFieldsOmitted(merchantWorkspace,keyReference);
            var review=$"{root}/api/occasion-review/{orderKey:D}/resolve";
            var reviewWorkspace=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
            var heldReview=await Read(HttpMethod.Get,reviewWorkspace,Admin);
            Assert.IsFalse(heldReview.GetProperty("canResolve").GetBoolean());
            Assert.AreEqual(due,heldReview.GetProperty("reviewNotBefore").GetDateTimeOffset());
            PrivateFieldsOmitted(heldReview,keyReference);
            var decision=new{retain=new[]{first.Key},reason="首次已验收，漏访一次按实付原路退款"};
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision);
            clock.Set(due.AddSeconds(1));
            var eligible=await Read(HttpMethod.Get,reviewWorkspace,Admin);
            Assert.IsTrue(eligible.GetProperty("canResolve").GetBoolean());
            Assert.IsFalse(eligible.GetProperty("requiresPhotoReview").GetBoolean());
            Assert.AreEqual(0,eligible.GetProperty("photos").GetArrayLength());
            var lines=eligible.GetProperty("lines").EnumerateArray().ToArray();
            Assert.IsTrue(lines.Single(item=>item.GetProperty("key").GetGuid()==first.Key).GetProperty("mustRetain").GetBoolean());
            Assert.IsFalse(lines.Single(item=>item.GetProperty("key").GetGuid()==second.Key).GetProperty("canRetain").GetBoolean());
            await Expect(HttpMethod.Post,review,Owner,HttpStatusCode.Forbidden,decision);
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{retain=new[]{first.Key,second.Key}});
            var resolved=await Read(HttpMethod.Post,review,Admin,decision);
            Assert.AreEqual(allocations[first.Key],resolved.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(allocations[second.Key],resolved.GetProperty("approvedRefund").GetDecimal());
            var refundKey=resolved.GetProperty("refundKey").GetGuid();
            await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
            Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,decision)).GetProperty("refundKey").GetGuid());
            await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,allocations[second.Key]);
            var refundCount=await db.ExecuteScalarAsync<int>("""
                SELECT count(*) FROM dbo.OccasionRefund r JOIN dbo.ShopOrder o ON o.Id=r.OrderId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey});
            Assert.AreEqual(1,refundCount);
            var accountingRefund=await db.QuerySingleAsync<decimal>("""
                SELECT r.Amount FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                WHERE o.ShopOrderKey=@orderKey AND r.RefundKey=@refundKey
                """,new{orderKey,refundKey});
            Assert.AreEqual(allocations[second.Key],accountingRefund);
            var closePath=$"{root}/api/order-dispute-review/{orderKey:D}/refund";
            var closed=await Read(HttpMethod.Post,closePath,Admin,new{refundKey});
            Assert.AreEqual("closed",closed.GetProperty("state").GetString());
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,closePath,Admin,new{refundKey})).GetProperty("state").GetString());
            var buyerClosed=await Read(HttpMethod.Get,workspacePath,buyer);
            Assert.IsTrue(buyerClosed.GetProperty("closed").GetBoolean());
            Assert.AreEqual(0m,buyerClosed.GetProperty("frozen").GetDecimal());
            Assert.AreEqual(visitPrice,buyerClosed.GetProperty("approvedRefund").GetDecimal());
            Assert.AreEqual(refundKey,buyerClosed.GetProperty("refundKey").GetGuid());
            Assert.AreEqual(JsonValueKind.String,buyerClosed.GetProperty("refundedAt").ValueKind);
            PrivateFieldsOmitted(buyerClosed,keyReference);
            return new{quoteKey,orderKey,paymentKey,paid=2*visitPrice,allocations,firstVisit,missedVisit=second,
                disputeId=dispute.GetProperty("id").GetGuid(),buyerEvidence,merchantEvidence,frozen,refundKey,refundCount,accountingRefund,
                retained=allocations[first.Key],refunded=allocations[second.Key],afterSale=new{available,buyerFrozen,merchantWorkspace,heldReview,eligible,buyerClosed}};

            async Task<object> CompleteOnScreenAsync()
            {
                var directory = Path.Combine(artifacts!, platform, "fulfillment");
                var before = clock.GetUtcNow();
                clock.Set(first.StartsAt);
                await Expect(HttpMethod.Get, firstRoute + "/visit-access", Owner, HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get, firstRoute + "/visit-access", outsider, HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get, firstRoute + "/visit-access", Admin, HttpStatusCode.Forbidden);
                await Expect(HttpMethod.Get, secondRoute + "/visit-access", worker, HttpStatusCode.NotFound);
                using var response = await SendAsync(api, HttpMethod.Get, firstRoute + "/visit-access", worker);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
                var access = await response.Content.ReadFromJsonAsync<ServiceVisitAccess>(Ct);
                Assert.AreEqual(60_000, access!.AvailableMilliseconds);
                clock.Set(first.EndsAt.AddSeconds(-2));
                var expiring = await Read(HttpMethod.Get, firstRoute + "/visit-access", worker);
                Assert.AreEqual(2000, expiring.GetProperty("availableMilliseconds").GetInt32());
                clock.Set(before);
                var timed = new { clockKey = fulfillmentClockKey, first.StartsAt, first.EndsAt, line = first.Key,
                    address, keyReference, workerToken = platform == "web" ? null : actors["careworker"].Token,
                    afterSale=afterSaleScreens, missedAt=second.EndsAt.AddMinutes(1), due,
                    reviewerToken=afterSaleScreens && platform!="web" ? actors["reviewer"].Token : null };
                await RunTimedFulfillmentScreensAsync(api, actors, "S21", platform, orderKey, directory, timed);
                var assigned = $"{orderRoute}/fulfillment?assigned=true";
                await Expect(HttpMethod.Get, assigned, outsider, HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get, firstRoute + "/visit-access", worker, HttpStatusCode.NotFound);
                var progress = (await Read(HttpMethod.Get, assigned, worker)).Deserialize<ServiceFulfillmentOrder>(
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                var served = progress.Lines.Single(line => line.LineKey == first.Key);
                var missed = progress.Lines.Single(line => line.LineKey == second.Key);
                Assert.IsTrue(served.Confirmed && served.Worked && served.Accepted);
                Assert.IsNotNull(served.HandoffKey);
                Assert.IsNotNull(served.ProofKey);
                Assert.IsFalse(missed.Worked || missed.Accepted || missed.HandoffKey.HasValue);
                var handoff = await Read(HttpMethod.Get, firstRoute + "/handoff", buyer);
                Assert.AreEqual(served.HandoffKey, handoff.GetProperty("handoffKey").GetGuid());
                Assert.AreEqual(JsonValueKind.String, handoff.GetProperty("confirmedAt").ValueKind);
                Assert.AreEqual(JsonValueKind.String, handoff.GetProperty("workKey").ValueKind);
                var proof = await Read(HttpMethod.Get, firstRoute + "/proof", buyer);
                return new { visit = first, handoff, proof, accepted = served.Accepted,
                    workerAccess = new { responseNoStore = true, before = 404, during = 200, atEnd = 404,
                        unassignedShopOwner = 404, outsideCustomer = 404, reviewer = 403, wrongVisit = 404 } };
            }

            async Task<object> CompleteVisitAsync(VisitSlot visit,string route,int sequence)
            {
                clock.Set(visit.StartsAt);
                await Expect(HttpMethod.Get,route+"/visit-access",outsider,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,route+"/visit-access",Owner,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,route+"/visit-access",Admin,HttpStatusCode.Forbidden);
                await Expect(HttpMethod.Get,(sequence==1?secondRoute:firstRoute)+"/visit-access",worker,HttpStatusCode.NotFound);
                using var accessResponse=await SendAsync(api,HttpMethod.Get,route+"/visit-access",worker);
                Assert.AreEqual(HttpStatusCode.OK,accessResponse.StatusCode);
                Assert.IsTrue(accessResponse.Headers.CacheControl?.NoStore==true);
                var access=await accessResponse.Content.ReadFromJsonAsync<JsonElement>(Ct);
                Assert.AreEqual(address,access.GetProperty("visitAddress").GetString());
                Assert.AreEqual(keyReference,access.GetProperty("keyHandoffReference").GetGuid());
                Assert.AreEqual(fields["scope"],access.GetProperty("careInstructions").GetString());
                var checkIn=new{key=Guid.NewGuid(),label=$"S21-{orderKey:N}-{sequence:D2}",note="到达预约地点，核对钥匙交接编号"};
                await Expect(HttpMethod.Post,route+"/visit-check-in",Owner,HttpStatusCode.NotFound,checkIn);
                await Read(HttpMethod.Post,route+"/visit-check-in",worker,checkIn);
                var work=new{key=Guid.NewGuid(),note="喂食、补水和清洁猫砂"};
                await Expect(HttpMethod.Post,route+"/visit-work",worker,HttpStatusCode.Conflict,work);
                await Expect(HttpMethod.Post,$"{route}/handoff/{checkIn.key:D}/confirm",outsider,HttpStatusCode.NotFound);
                await Read(HttpMethod.Post,$"{route}/handoff/{checkIn.key:D}/confirm",buyer);
                await Read(HttpMethod.Post,route+"/visit-work",worker,work);
                var proof=new{proofKey=Guid.NewGuid(),unitsDelivered=1,evidence="已完成喂食、补水和猫砂检查",
                    incidentNote="饮水碗翻倒，已换水并登记"};
                clock.Set(visit.EndsAt.AddMinutes(-1));
                await Expect(HttpMethod.Post,route+"/proof",worker,HttpStatusCode.Conflict,proof);
                clock.Set(visit.EndsAt);
                await Expect(HttpMethod.Get,route+"/visit-access",worker,HttpStatusCode.NotFound);
                await Read(HttpMethod.Post,route+"/proof",worker,proof);
                await Expect(HttpMethod.Get,route+"/proof",outsider,HttpStatusCode.NotFound);
                Assert.AreEqual(proof.incidentNote,(await Read(HttpMethod.Get,route+"/proof",buyer)).GetProperty("incidentNote").GetString());
                await Expect(HttpMethod.Post,route+"/accept",Owner,HttpStatusCode.NotFound,new{proof.proofKey});
                var accepted=await Read(HttpMethod.Post,route+"/accept",buyer,new{proof.proofKey});
                return new{visit,handoff=checkIn.key,workKey=work.key,proof,accepted};
            }
        }

        Task<Guid> PaymentKeyAsync(Guid orderKey)=>db.QuerySingleAsync<Guid>("""
            SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
            WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
            """,new{orderKey});

        static void PrivateFieldsOmitted(JsonElement payload,Guid keyReference)
        {
            var body=payload.GetRawText();
            Assert.IsFalse(body.Contains(keyReference.ToString("D"),StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(payload.ToString().Contains(address,StringComparison.Ordinal));
            Assert.IsFalse(body.Contains("\"visitAddress\"",StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(payload.TryGetProperty("careAccess",out _));
        }

        Task WriteAsync(string path,object evidence)=>
            File.WriteAllTextAsync(path,JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}),Ct);

        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(status,response.StatusCode,$"{method} {path}: "+await response.Content.ReadAsStringAsync(Ct));
        }
    }

    private sealed record VisitSlot(Guid Key,DateTimeOffset StartsAt,DateTimeOffset EndsAt);
    private sealed record CareSample(Guid QuoteKey,VisitSlot First,VisitSlot Second,DateTimeOffset Due,Guid KeyReference);
    private sealed record VisitAllocation(Guid LineKey,decimal Amount);
}
