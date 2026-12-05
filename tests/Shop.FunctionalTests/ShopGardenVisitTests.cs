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
    public Task GardenVisitsS24ReschedulesWithoutRepricingAndRefundsUnusedShares()=>VerifyTradeAsync("S24",0);

    [TestMethod]
    public Task S24ListingTrialChecksOutAndRefundsLockedSharesOnThreePlatforms()=>VerifyTradeAsync("S24",0,listingTrial:true);

    [TestMethod]
    public Task GardenVisitsS24DisputeHoldsUnusedSharesPastExpiryAndRefundsOnce() => VerifyTradeAsync("S24",0,gardenDispute:true);

    [TestMethod]
    public Task GardenVisitsS24AfterSaleOnThreePlatforms() => VerifyTradeAsync("S24",0,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task GardenVisitsS24MutualEarlyTerminationReleasesSlotsAndRefundsOnce()=>
        VerifyTradeAsync("S24",0,gardenTermination:true);

    [TestMethod]
    public Task GardenVisitsS24EarlyTerminationOnThreePlatforms() =>
        VerifyTradeAsync("S24",0,fulfillmentUi:true,afterSaleScreens:true,gardenTermination:true);

    private async Task VerifyGardenVisitsAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool listingTrial,bool gardenDispute,string? afterSaleClockKey,bool gardenTermination)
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
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        var orders=new Dictionary<string,GardenOrder>();
        if(listingTrial)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            var plans=new Dictionary<string,GardenPlan>
            {
                ["web"]=await OfferAsync(now,checkQuote:true),
                ["windows"]=await OfferAsync(now.AddHours(2),checkQuote:false),
                ["android"]=await OfferAsync(now.AddHours(4),checkQuote:false)
            };
            await PlaceOrdersAsync(artifacts!,plans);
            foreach(var (platform,plan) in plans)
            {
                var path=platform=="web"?Path.Combine(artifacts!,"web","order.json"):Path.Combine(artifacts!,platform,"S24","order.json");
                var placed=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path,Ct));
                Assert.AreEqual(draftKey,placed.GetProperty("draftKey").GetGuid());
                Assert.AreEqual(total,placed.GetProperty("total").GetDecimal());
                var orderKey=placed.GetProperty("orderKey").GetGuid();
                var approved=await Read(HttpMethod.Get,Quote(plan.QuoteKey),buyer);
                Assert.AreEqual(JsonValueKind.String,approved.GetProperty("approvedAt").ValueKind);
                await pay(await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer),orderKey);
                orders.Add(platform,new(plan,orderKey));
            }
            Assert.AreEqual(3,orders.Values.Select(order=>order.OrderKey).Distinct().Count());
        }
        else
        {
            var platforms=afterSaleClockKey is null ? new[]{"backend"} : new[]{"web","windows","android"};
            if(afterSaleClockKey is not null) Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            foreach(var platform in platforms)
            {
                var plan=await OfferAsync(now.AddHours(2*orders.Count),checkQuote:orders.Count==0);
                var orderKey=Guid.NewGuid();
                var checkout=new{requestId=orderKey,expectedTotal=total};
                await Expect(HttpMethod.Post,Quote(plan.QuoteKey)+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
                await Read(HttpMethod.Post,Quote(plan.QuoteKey)+"/approve",buyer,new{expectedTotal=total});
                var orderDraft=await Read(HttpMethod.Post,Quote(plan.QuoteKey)+"/checkout",buyer,checkout);
                if(gardenTermination)
                    await Expect(HttpMethod.Post,$"{root}/api/occasion/orders/{orderKey:D}/garden-terminations",Owner,HttpStatusCode.Conflict,
                        new{agreementKey=Guid.NewGuid(),reason="尚未支付不能发起提前解约",expectedRefund=total});
                await pay(orderDraft,orderKey);
                orders.Add(platform,new(plan,orderKey));
            }
        }

        fields["package_fee"]="888.00";
        await Read(HttpMethod.Put,draftPath,Owner,new SaveListingEditDraft("S24",template.Version,template.Example,fields,draft.GetProperty("revision").GetInt64()));
        foreach(var (platform,order) in orders)
        {
            clock.Set(now);
            var receipt=await FinishAsync(platform,order);
            if(!string.IsNullOrWhiteSpace(artifacts))
            {
                Directory.CreateDirectory(artifacts);
                var name=gardenTermination?(afterSaleClockKey is null?"S24-termination.json":platform+"-termination.json"):gardenDispute?"S24-dispute.json":listingTrial||afterSaleClockKey is not null?platform+"-processing.json":"S24-transaction.json";
                await SaveAsync(Path.Combine(artifacts,name),receipt);
            }
        }

        async Task<GardenPlan> OfferAsync(DateTimeOffset start,bool checkQuote)
        {
            var slots=new[]{1,3,5,6}.Select(day=>new GardenSlot(Guid.NewGuid(),start.AddDays(day))).ToArray();
            var lines=slots.Select((slot,index)=>new{lineKey=slot.LineKey,kind="GardenVisit",terms="修剪及除草",
                worker=Owner,startsAt=slot.StartsAt,endsAt=slot.StartsAt.AddMinutes(45),units=1,unitPrice=index==3?remainder:ordinary}).ToArray();
            var quoteKey=Guid.NewGuid();
            var offer=new{quoteKey,category="S24",buyer,title=template.Example,location="隔离花圃",dueAt=due,draftKey,lines};
            if(checkQuote)
            {
                await Expect(HttpMethod.Post,quotes,Owner,HttpStatusCode.NotFound,offer with{draftKey=Guid.NewGuid()});
                await Expect(HttpMethod.Post,quotes,Owner,HttpStatusCode.Conflict,offer with{lines=lines[..3]});
                await Expect(HttpMethod.Post,quotes,Owner,HttpStatusCode.Conflict,
                    offer with{lines=new[]{lines[0] with{unitPrice=remainder},lines[1],lines[2],lines[3] with{unitPrice=ordinary}}});
            }
            var quote=await Read(HttpMethod.Post,quotes,Owner,offer);
            Assert.AreEqual(total,quote.GetProperty("total").GetDecimal());
            Assert.HasCount(4,quote.GetProperty("lines").EnumerateArray().ToArray());
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=400m});
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",outsider,HttpStatusCode.NotFound,new{expectedTotal=total});
            return new(quoteKey,slots,start.AddDays(7));
        }

        async Task PlaceOrdersAsync(string directory,Dictionary<string,GardenPlan> plans)
        {
            var galleryPath=$"{listing}/galleries/draft/{draftKey:D}";
            var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(options)!;
            var image=gallery.Samples.Single().ImageKey;
            gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{image:D}?revision={gallery.Revision}",Owner)).Deserialize<ListingGallery>(options)!;
            await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,gallery.Images.Select(item=>item.ImageKey).ToArray(),image));
            using var picture=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{image:D}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,picture.StatusCode);
            var cover=Convert.ToHexStringLower(SHA256.HashData(await picture.Content.ReadAsByteArrayAsync(Ct)));
            var revision=draft.GetProperty("revision").GetInt64();
            await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
            {
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code="S24",draftKey,quote=plans["web"].QuoteKey,revision,total,cover,quantity=1})
            },listingWorkspace:true);
            await SaveAsync(Path.Combine(directory,"web-receipts.json"),new[]{new{code="S24",draftKey,templateVersion=template.Version,
                second=image,trial=new{windows=plans["windows"].QuoteKey,android=plans["android"].QuoteKey}}});
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
        }

        async Task<object> FinishAsync(string platform,GardenOrder order)
        {
            var (plan,orderKey)=order;
            var (quoteKey,lines,newStart)=plan;
            var quotePath=Quote(quoteKey);
            var orderPath=$"{root}/commerce/occasion-orders/{orderKey:D}";
            Assert.AreEqual(quoteKey,(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("quoteKey").GetGuid());
            var allocations=(await db.QueryAsync<GardenAllocation>("""
                SELECT l.LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrder o JOIN dbo.OccasionOrderLine l ON l.OrderId=o.Id
                JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey})).ToDictionary(x=>x.LineKey,x=>x.Amount);
            CollectionAssert.AreEqual(new[]{ordinary,ordinary,ordinary,remainder},lines.Select(line=>allocations[line.LineKey]).ToArray());
            var changed=lines[2];
            var changeKey=Guid.NewGuid();
            var change=new{changeKey,startsAt=newStart,endsAt=newStart.AddMinutes(45)};
            var proposedPath=Seller(changed.LineKey)+"/garden-reschedule";
            var decisionPath=$"{orderPath}/garden-reschedules/{changeKey}";
            await Expect(HttpMethod.Post,proposedPath,Owner,HttpStatusCode.Conflict,change with{startsAt=lines[3].StartsAt,endsAt=lines[3].StartsAt.AddMinutes(45)});
            await Expect(HttpMethod.Post,proposedPath,Owner,HttpStatusCode.Conflict,change with{startsAt=due,endsAt=due.AddMinutes(45)});
            var proposed=await Read(HttpMethod.Post,proposedPath,Owner,change);
            Assert.AreEqual(JsonValueKind.Null,proposed.GetProperty("accepted").ValueKind);
            Assert.AreEqual(changed.StartsAt,(await Visit(changed.LineKey)).GetProperty("startsAt").GetDateTimeOffset());
            await Expect(HttpMethod.Get,decisionPath,outsider,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,decisionPath,outsider,HttpStatusCode.NotFound,new{accepted=true});
            var decided=await Read(HttpMethod.Post,decisionPath,buyer,new{accepted=true});
            Assert.IsTrue(decided.GetProperty("accepted").GetBoolean());
            Assert.IsTrue((await Read(HttpMethod.Post,decisionPath,buyer,new{accepted=true})).GetProperty("accepted").GetBoolean());
            var moved=await Visit(changed.LineKey);
            Assert.AreEqual(newStart,moved.GetProperty("startsAt").GetDateTimeOffset());
            Assert.AreEqual(ordinary,moved.GetProperty("unitPrice").GetDecimal());
            Assert.AreEqual(remainder,(await Visit(lines[3].LineKey)).GetProperty("unitPrice").GetDecimal());
            var original=await Read(HttpMethod.Get,quotePath,buyer);
            Assert.AreEqual(changed.StartsAt,original.GetProperty("lines")[2].GetProperty("startsAt").GetDateTimeOffset());
            Assert.AreEqual(total,original.GetProperty("total").GetDecimal());
            var lockedAfterReschedule=(await db.QueryAsync<GardenAllocation>("""
                SELECT l.LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrder o JOIN dbo.OccasionOrderLine l ON l.OrderId=o.Id
                JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey})).ToDictionary(x=>x.LineKey,x=>x.Amount);
            CollectionAssert.AreEqual(lines.Select(line=>allocations[line.LineKey]).ToArray(),
                lines.Select(line=>lockedAfterReschedule[line.LineKey]).ToArray());

            var first=await CompleteVisit(lines[0].LineKey,lines[0].StartsAt);
            if(gardenTermination)
            {
                var second=await CompleteVisit(lines[1].LineKey,lines[1].StartsAt);
                return afterSaleClockKey is null ? await VerifyTerminationAsync(first,second) :
                    await VerifyTerminationScreensAsync(first,second);
            }
            clock.Set(changed.StartsAt);
            await Expect(HttpMethod.Post,Seller(changed.LineKey)+"/handoff",Owner,HttpStatusCode.Conflict,
                new{key=Guid.NewGuid(),label="旧档期尝试签到",note="尚未到新档期"});
            var third=await CompleteVisit(changed.LineKey,newStart);
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            var unused=new[]{lines[1],lines[3]}.Select(slot=>new{slot.LineKey,share=allocations[slot.LineKey]}).ToArray();
            var refundable=unused.Sum(slot=>slot.share);
            Assert.AreEqual(expectedRefund,refundable);
            Assert.AreEqual(refundable,await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey}));
            var paymentKey=await db.QuerySingleAsync<Guid>("""
                SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                """,new{orderKey});
            await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,0m);
            if(afterSaleClockKey is not null)
            {
                Assert.IsTrue(clock.GetUtcNow()<due);
                var (final,recorded,checks)=await WalkAfterSaleAsync();
                var (finalFunds,postedCount)=await VerifyFinalFundsAsync(paymentKey,refundable);
                Assert.AreEqual(finalFunds.RefundKey,final.RefundKey);
                return new{category="S24",platform,draftKey,quoteKey,orderKey,originalSchedule=lines,allocations,change=decided,
                    accepted=new[]{first,third},unused,deadline=due,final,review=recorded,uiChecks=checks,funds=finalFunds,refundCount=postedCount};
            }
            var settlePath=orderPath+"/settle";
            var settlementActor=buyer;
            object? decision=null;
            object? disputeReceipt=null;
            if(gardenDispute)
            {
                var reviewer=actors["reviewer"].Person;
                Assert.AreEqual(3,new[]{buyer,Owner,reviewer}.Distinct().Count());
                var disputePath=$"{root}/commerce/orders/{orderKey:D}/dispute";
                var openAt=clock.GetUtcNow();
                Assert.IsTrue(openAt<due);
                var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="只完成并验收两次园艺养护，申请退回其余两次。"});
                Assert.AreEqual("open",dispute.GetProperty("state").GetString());
                var beforeExpiry=await ReadFrozenBalanceAsync();
                await Expect(HttpMethod.Post,$"{root}/api/occasion/orders/{orderKey:D}/garden-terminations",Owner,HttpStatusCode.Conflict,
                    new{agreementKey=Guid.NewGuid(),reason="争议期间不能转协商解约",expectedRefund});

                clock.Set(due.AddSeconds(1));
                await Expect(HttpMethod.Post,settlePath,buyer,HttpStatusCode.Conflict);
                var pending=await Read(HttpMethod.Get,disputePath,buyer);
                Assert.AreEqual(dispute.GetProperty("id").GetGuid(),pending.GetProperty("id").GetGuid());
                Assert.AreEqual("open",pending.GetProperty("state").GetString());
                var afterExpiry=await ReadFrozenBalanceAsync();

                var reviewPath=$"{root}/api/occasion-review/{orderKey:D}/resolve";
                var review=new{retain=new[]{lines[0].LineKey,changed.LineKey},reason="保留已验收两次，其余按成交分摊原路退款。"};
                var buyerEvidence=new{requestId=Guid.NewGuid(),statement="只完成并验收原第 1、3 次，原第 2、4 次均未到访。"};
                var merchantEvidence=new{requestId=Guid.NewGuid(),statement="核对档期与作业记录，原第 2、4 次没有到访或报告。"};
                await Read(HttpMethod.Post,disputePath+"/evidence",buyer,buyerEvidence);
                await Expect(HttpMethod.Post,reviewPath,reviewer,HttpStatusCode.Conflict,review);
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey:D}/evidence",Owner,merchantEvidence);
                var submitted=await Read(HttpMethod.Get,disputePath,buyer);
                CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},submitted.GetProperty("evidence").EnumerateArray()
                    .Select(evidence=>evidence.GetProperty("party").GetString()).ToArray());
                await Expect(HttpMethod.Post,reviewPath,buyer,HttpStatusCode.Forbidden,review);
                await Expect(HttpMethod.Post,reviewPath,Owner,HttpStatusCode.Forbidden,review);
                await Expect(HttpMethod.Post,reviewPath,reviewer,HttpStatusCode.Conflict,
                    review with{retain=[..review.retain,lines[3].LineKey]});
                await Expect(HttpMethod.Post,reviewPath,reviewer,HttpStatusCode.Conflict,review with{retain=[lines[0].LineKey]});
                settlePath=reviewPath;
                settlementActor=reviewer;
                decision=review;
                disputeReceipt=new{dispute,openAt,beforeExpiry,afterExpiry,expirySettlementStatus=(int)HttpStatusCode.Conflict,
                    buyerEvidence,merchantEvidence,submitted,review,actors=new{buyer,merchant=Owner,reviewer}};
            }
            else
                clock.Set(due.AddSeconds(1));

            var results=await Task.WhenAll(SubmitSettlementAsync(),SubmitSettlementAsync());
            var refundKey=results[0].GetProperty("refundKey").GetGuid();
            foreach(var result in results)
            {
                Assert.AreEqual(refundKey,result.GetProperty("refundKey").GetGuid());
                Assert.AreEqual(earned,result.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(refundable,result.GetProperty("approvedRefund").GetDecimal());
            }
            await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
            var retried=await SubmitSettlementAsync();
            Assert.AreEqual(refundKey,retried.GetProperty("refundKey").GetGuid());
            JsonElement[]? refundConfirmations=null;
            if(gardenDispute)
            {
                var confirmPath=$"{root}/api/order-dispute-review/{orderKey:D}/refund";
                refundConfirmations=
                [
                    await Read(HttpMethod.Post,confirmPath,settlementActor,new{refundKey}),
                    await Read(HttpMethod.Post,confirmPath,settlementActor,new{refundKey})
                ];
                foreach(var confirmation in refundConfirmations)
                {
                    Assert.AreEqual("closed",confirmation.GetProperty("state").GetString());
                    Assert.AreEqual(refundKey,confirmation.GetProperty("refundKey").GetGuid());
                }
            }
            var (funds,refundCount)=await VerifyFinalFundsAsync(paymentKey,refundable);
            return new{category="S24",draftKey,quoteKey,orderKey,originalSchedule=lines,allocations,change=decided,accepted=new[]{first,third},
                unused,deadline=due,disputeReceipt,settlementAttempts=results.Append(retried),refundConfirmations,funds,refundCount};

            async Task<object> VerifyTerminationScreensAsync(object first,object second)
            {
                var payment=await db.QuerySingleAsync<Guid>("""
                    SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                    WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                    """,new{orderKey});
                var competingQuote=Guid.NewGuid();
                var competingStarts=new[]{newStart,lines[3].StartsAt,newStart.AddDays(1),
                    newStart.AddDays(2)};
                await Read(HttpMethod.Post,quotes,Owner,new{quoteKey=competingQuote,category="S24",buyer=outsider,
                    title=template.Example,location="模拟相同时段复订",dueAt=due,draftKey,
                    lines=competingStarts.Select(startsAt=>new{lineKey=Guid.NewGuid(),kind="GardenVisit",terms="复订相同工人",
                        worker=Owner,startsAt,endsAt=startsAt.AddMinutes(45),units=1,unitPrice=222m}).ToArray()});
                await Read(HttpMethod.Post,Quote(competingQuote)+"/approve",outsider,new{expectedTotal=888m});
                var booking=new{requestId=Guid.NewGuid(),expectedTotal=888m};
                var checkoutPath=Quote(competingQuote)+"/checkout";
                await Expect(HttpMethod.Post,checkoutPath,outsider,HttpStatusCode.Conflict,booking);

                var output=Path.Combine(artifacts!,platform,"early-termination");
                await RunTimedFulfillmentScreensAsync(api,actors,"S24",platform,orderKey,output,new
                {
                    afterSale=true, gardenTermination=true, reviewerToken=platform=="web"?null:actors["reviewer"].Token,
                    retained=new[]{lines[0].LineKey,lines[1].LineKey}, released=new[]{changed.LineKey,lines[3].LineKey},
                    repeatQuote=competingQuote,repeatOrder=booking.requestId,outsiderToken=actors["other"].Token
                });

                var workspace=OrderAfterSale.ViewPath(1,orderKey,OrderAfterSaleRole.Buyer);
                await Expect(HttpMethod.Get,workspace,outsider,HttpStatusCode.NotFound);
                var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                var buyerView=(await Read(HttpMethod.Get,workspace,buyer)).Deserialize<OrderAfterSaleView>(options)!;
                var sellerView=(await Read(HttpMethod.Get,OrderAfterSale.ViewPath(1,orderKey,OrderAfterSaleRole.Merchant),Owner))
                    .Deserialize<OrderAfterSaleView>(options)!;
                Assert.AreEqual(total,buyerView.Paid);
                var agreement=buyerView.GardenTermination!;
                Assert.AreEqual("Accepted",agreement.Status);
                Assert.IsTrue(agreement.RefundedAt.HasValue && !agreement.CanDecide && !sellerView.GardenTermination!.CanPropose);
                Assert.AreEqual(agreement.AgreementKey,sellerView.GardenTermination!.AgreementKey);
                Assert.AreEqual(agreement.RefundKey,sellerView.GardenTermination.RefundKey);
                Assert.AreEqual(earned,agreement.Retained.Sum(slot=>slot.Allocation));
                Assert.AreEqual(expectedRefund,agreement.RefundAmount);
                var (funds,refundCount)=await VerifyFinalFundsAsync(payment,expectedRefund);
                Assert.AreEqual(agreement.RefundKey,funds.RefundKey);

                var rebooked=await Read(HttpMethod.Post,checkoutPath,outsider,booking);
                Assert.AreEqual(booking.requestId,rebooked.GetProperty("requestId").GetGuid());
                var released=(await db.QueryAsync<Guid>("""
                    SELECT l.LineKey FROM dbo.OccasionOrderLine l JOIN dbo.ShopOrder o ON o.Id=l.OrderId
                    WHERE o.ShopOrderKey=@orderKey AND l.GardenReleasedAt IS NOT NULL
                    """,new{orderKey})).ToArray();
                CollectionAssert.AreEquivalent(new[]{changed.LineKey,lines[3].LineKey},released);
                var final=await Read(HttpMethod.Get,$"{orderPath}/garden-terminations/{agreement.AgreementKey:D}",buyer);
                return new{category="S24",platform,draftKey,quoteKey,orderKey,originalSchedule=lines,allocations,change=decided,
                    accepted=new[]{first,second},final,funds,refundCount,rebooking=new{orderKey=booking.requestId,released,
                    slots=competingStarts.Take(2).ToArray(),blockedBeforeProposal=true,blockedBeforeConfirmation=true}};
            }

            async Task<object> VerifyTerminationAsync(object first,object second)
            {
                var payment=await db.QuerySingleAsync<Guid>("""
                    SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                    WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                    """,new{orderKey});
                var sellerPath=$"{root}/api/occasion/orders/{orderKey:D}/garden-terminations";
                var buyerPath=orderPath+"/garden-terminations";
                var terminationAt=clock.GetUtcNow();
                Assert.IsTrue(terminationAt<lines[3].StartsAt && terminationAt<newStart && terminationAt<due);
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);

                var competingQuote=Guid.NewGuid();
                var competingStarts=new[]{lines[3].StartsAt,newStart,newStart.AddHours(2),newStart.AddHours(4)};
                var handover=new{quoteKey=competingQuote,category="S24",buyer=outsider,title=template.Example,
                    location="模拟另一户园艺预约",dueAt=due,draftKey,
                    lines=competingStarts.Select(startsAt=>new{lineKey=Guid.NewGuid(),kind="GardenVisit",terms="复订相同工人",
                        worker=Owner,startsAt,endsAt=startsAt.AddMinutes(45),units=1,unitPrice=222m}).ToArray()};
                await Read(HttpMethod.Post,quotes,Owner,handover);
                await Read(HttpMethod.Post,Quote(competingQuote)+"/approve",outsider,new{expectedTotal=888m});
                var booking=new{requestId=Guid.NewGuid(),expectedTotal=888m};
                var rebookPath=Quote(competingQuote)+"/checkout";
                await Expect(HttpMethod.Post,rebookPath,outsider,HttpStatusCode.Conflict,booking);

                var proposal=new{agreementKey=Guid.NewGuid(),reason="客户与店主约定提前取消尚未开始的两次养护。",expectedRefund};
                await Expect(HttpMethod.Post,sellerPath,Owner,HttpStatusCode.Conflict,proposal with{expectedRefund=200m});
                clock.Set(lines[3].StartsAt);
                await Expect(HttpMethod.Post,sellerPath,Owner,HttpStatusCode.Conflict,proposal);
                clock.Set(terminationAt);
                var pending=await Read(HttpMethod.Post,sellerPath,Owner,proposal);
                var replayProposal=await Read(HttpMethod.Post,sellerPath,Owner,proposal);
                Assert.AreEqual("Pending",pending.GetProperty("status").GetString());
                Assert.AreEqual(pending.GetRawText(),replayProposal.GetRawText());
                Assert.AreEqual(Owner,pending.GetProperty("proposedBy").GetGuid());
                var decisionPath=$"{buyerPath}/{proposal.agreementKey:D}";
                await Expect(HttpMethod.Get,decisionPath,outsider,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Post,decisionPath,outsider,HttpStatusCode.NotFound,new{accepted=true,expectedRefund});
                await Expect(HttpMethod.Post,decisionPath,Owner,HttpStatusCode.NotFound,new{accepted=true,expectedRefund});
                await Expect(HttpMethod.Post,decisionPath,buyer,HttpStatusCode.Conflict,new{accepted=true,expectedRefund=200m});
                await Expect(HttpMethod.Post,rebookPath,outsider,HttpStatusCode.Conflict,booking);
                await VerifyGatewayRefundAsync(gateway,payment,orderKey,0m);

                var declined=await Read(HttpMethod.Post,decisionPath,buyer,new{accepted=false,expectedRefund});
                Assert.AreEqual("Declined",declined.GetProperty("status").GetString());
                await Expect(HttpMethod.Post,rebookPath,outsider,HttpStatusCode.Conflict,booking);
                await VerifyGatewayRefundAsync(gateway,payment,orderKey,0m);
                await Expect(HttpMethod.Post,decisionPath,buyer,HttpStatusCode.Conflict,new{accepted=true,expectedRefund});

                var stale=proposal with{agreementKey=Guid.NewGuid()};
                await Read(HttpMethod.Post,sellerPath,Owner,stale);
                // Shift the third visit and restore it after checking the stale proposal.
                var editedStart=newStart.AddHours(-1);
                var drift=await MoveAsync(editedStart);
                await Expect(HttpMethod.Post,$"{buyerPath}/{stale.agreementKey:D}",buyer,HttpStatusCode.Conflict,
                    new{accepted=true,expectedRefund});
                var restored=await MoveAsync(newStart);
                await Expect(HttpMethod.Post,rebookPath,outsider,HttpStatusCode.Conflict,booking);

                var acceptedProposal=proposal with{agreementKey=Guid.NewGuid()};
                var newest=await Read(HttpMethod.Post,sellerPath,Owner,acceptedProposal);
                var superseded=await Read(HttpMethod.Get,$"{buyerPath}/{stale.agreementKey:D}",buyer);
                Assert.AreEqual("Superseded",superseded.GetProperty("status").GetString());
                var plan=newest.GetProperty("plan");
                CollectionAssert.AreEquivalent(new[]{lines[0].LineKey,lines[1].LineKey},plan.GetProperty("retained").EnumerateArray()
                    .Select(slot=>slot.GetProperty("lineKey").GetGuid()).ToArray());
                var release=plan.GetProperty("released").EnumerateArray().ToDictionary(slot=>slot.GetProperty("lineKey").GetGuid());
                Assert.AreEqual(2,release.Count);
                Assert.AreEqual(ordinary,release[changed.LineKey].GetProperty("allocation").GetDecimal());
                Assert.AreEqual(remainder,release[lines[3].LineKey].GetProperty("allocation").GetDecimal());
                Assert.AreEqual(newStart,release[changed.LineKey].GetProperty("startsAt").GetDateTimeOffset());

                var confirmation=$"{buyerPath}/{acceptedProposal.agreementKey:D}";
                settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
                var results=await Task.WhenAll(
                    Read(HttpMethod.Post,confirmation,buyer,new{accepted=true,expectedRefund}),
                    Read(HttpMethod.Post,confirmation,buyer,new{accepted=true,expectedRefund}));
                var refundKey=results[0].GetProperty("refundKey").GetGuid();
                foreach(var result in results)
                {
                    Assert.AreEqual("Accepted",result.GetProperty("status").GetString());
                    Assert.AreEqual(buyer,result.GetProperty("decidedBy").GetGuid());
                    Assert.AreEqual(terminationAt,result.GetProperty("decidedAt").GetDateTimeOffset());
                    Assert.AreEqual(expectedRefund,result.GetProperty("refundAmount").GetDecimal());
                    Assert.AreEqual(refundKey,result.GetProperty("refundKey").GetGuid());
                    Assert.AreEqual(JsonValueKind.Null,result.GetProperty("refundedAt").ValueKind);
                }
                await VerifyGatewayRefundAsync(gateway,payment,orderKey,0m);
                var released=(await db.QueryAsync<Guid>("""
                    SELECT l.LineKey FROM dbo.OccasionOrderLine l JOIN dbo.ShopOrder o ON o.Id=l.OrderId
                    WHERE o.ShopOrderKey=@orderKey AND l.GardenReleasedAt IS NOT NULL
                    """,new{orderKey})).ToArray();
                CollectionAssert.AreEquivalent(release.Keys.ToArray(),released);
                Assert.AreEqual("RefundPending",(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("state").GetString());
                await Expect(HttpMethod.Post,Seller(changed.LineKey)+"/handoff",Owner,HttpStatusCode.Conflict,
                    new{key=Guid.NewGuid(),label="解约后尝试签到",note="已释放的档期不能再履约"});
                await Expect(HttpMethod.Post,$"{root}/commerce/orders/{orderKey:D}/dispute",buyer,HttpStatusCode.Conflict,
                    new{reason="已确认提前解约的订单不能重复开启退款流程"});
                settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
                var rebooked=await Read(HttpMethod.Post,rebookPath,outsider,booking);
                Assert.AreEqual(booking.requestId,rebooked.GetProperty("requestId").GetGuid());
                var replacement=await Read(HttpMethod.Get,$"{root}/commerce/occasion-orders/{booking.requestId:D}",outsider);
                var bookedSlots=replacement.GetProperty("lines").EnumerateArray().Select(slot=>slot.GetProperty("startsAt").GetDateTimeOffset()).ToArray();
                CollectionAssert.IsSubsetOf(new[]{lines[3].StartsAt,newStart},bookedSlots);
                await db.ExecuteAsync("UPDATE dbo.OccasionRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
                var retried=await Read(HttpMethod.Post,confirmation,buyer,new{accepted=true,expectedRefund});
                Assert.AreEqual(refundKey,retried.GetProperty("refundKey").GetGuid());
                await wait(async()=>await db.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
                var (funds,ledgerCount)=await VerifyFinalFundsAsync(payment,expectedRefund);
                Assert.AreEqual(refundKey,funds.RefundKey);
                var final=await Read(HttpMethod.Post,confirmation,buyer,new{accepted=true,expectedRefund});
                Assert.AreEqual(refundKey,final.GetProperty("refundKey").GetGuid());
                Assert.AreEqual(JsonValueKind.String,final.GetProperty("refundedAt").ValueKind);
                var sellerReceipt=await Read(HttpMethod.Get,$"{sellerPath}/{acceptedProposal.agreementKey:D}",Owner);
                Assert.AreEqual(final.GetRawText(),sellerReceipt.GetRawText());
                return new{category="S24",draftKey,quoteKey,orderKey,originalSchedule=lines,allocations,change=decided,
                    accepted=new[]{first,second},declined,stale,superseded,drift,restored,agreementKey=acceptedProposal.agreementKey,deadline=due,
                    refunds=results,final,funds,refundCount=ledgerCount,
                    guards=new{blockedBeforePayment=true,blockedAfterVisitStart=true,wrongRefundRejected=true,
                        thirdPartyRejected=true,selfConfirmationRejected=true,staleScheduleRejected=true},
                    rebooking=new{quoteKey=competingQuote,orderKey=booking.requestId,blockedBefore=true,blockedWhilePending=true,
                        blockedAfterDecline=true,rebookedWhileRefundPending=true,released,bookedSlots}};

                async Task<JsonElement> MoveAsync(DateTimeOffset start)
                {
                    var key=Guid.NewGuid();
                    await Read(HttpMethod.Post,proposedPath,Owner,new{changeKey=key,startsAt=start,endsAt=start.AddMinutes(45)});
                    return await Read(HttpMethod.Post,$"{orderPath}/garden-reschedules/{key:D}",buyer,new{accepted=true});
                }
            }

            Task<JsonElement> SubmitSettlementAsync() => Read(HttpMethod.Post,settlePath,settlementActor,decision);

            async Task<(OrderAfterSaleView Final, OrderAfterSaleView Review, JsonElement Checks)> WalkAfterSaleAsync()
            {
                var retained=new[]{lines[0].LineKey,changed.LineKey};
                var visits=lines.Select(line=>new{key=line.LineKey,share=allocations[line.LineKey],accepted=retained.Contains(line.LineKey)}).ToArray();
                var output=Path.Combine(artifacts!,platform,"after-sale");
                var caseData=new{afterSale=true,clockKey=afterSaleClockKey,due,afterDue=due.AddSeconds(1),visits,retained,
                    buyerToken=platform=="web"?actors["customer"].Token:null,
                    reviewerToken=platform=="web"?null:actors["reviewer"].Token};
                await RunTimedFulfillmentScreensAsync(api,actors,"S24",platform,orderKey,output,caseData);
                var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                var sale=$"{root}/commerce/orders/{orderKey:D}/dispute/workspace";
                var reviewPath=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
                var final=(await Read(HttpMethod.Get,sale,buyer)).Deserialize<OrderAfterSaleView>(options)!;
                var recorded=(await Read(HttpMethod.Get,reviewPath,Admin)).Deserialize<OrderAfterSaleView>(options)!;
                Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
                Assert.AreEqual(total,final.Paid);
                Assert.AreEqual(0m,final.Frozen);
                Assert.AreEqual(refundable,final.ApprovedRefund);
                CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(e=>e.Party).ToArray());
                CollectionAssert.AreEqual(lines.Select(line=>line.LineKey).ToArray(),recorded.Lines.Select(line=>line.Key).ToArray());
                CollectionAssert.AreEqual(visits.Select(visit=>visit.share).ToArray(),recorded.Lines.Select(line=>line.Allocation).ToArray());
                CollectionAssert.AreEqual(retained,recorded.Lines.Where(line=>line.MustRetain).Select(line=>line.Key).ToArray());
                Assert.IsTrue(recorded.Lines.Where(line=>line.MustRetain).All(line=>line.AcceptedAt.HasValue && line.ProofKey.HasValue));
                Assert.AreEqual(newStart,recorded.Lines.Single(line=>line.Key==changed.LineKey).AppointmentAt);
                await Expect(HttpMethod.Get,sale,outsider,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
                var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(
                    Path.Combine(output,platform=="web"?"S24":Path.Combine(platform,"S24"),"after-sale-checks.json"),Ct));
                Assert.AreEqual(refundable,checks.GetProperty("expiredFreeze").GetDecimal());
                Assert.AreEqual(final.RefundKey,checks.GetProperty("refundKey").GetGuid());
                Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
                return (final,recorded,checks);
            }

            async Task<(ServiceTestPayment Funds,int Count)> VerifyFinalFundsAsync(Guid originalPayment,decimal refund)
            {
                var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                    SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                        coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                        r.RefundKey,r.Amount,r.FundTransactionId FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey});
                Assert.AreEqual(total,funds.Paid);
                Assert.AreEqual(earned,funds.Earned);
                Assert.AreEqual(refund,funds.Amount);
                Assert.AreEqual(0m,funds.Residual);
                Assert.AreEqual(originalPayment,funds.PaymentKey);
                await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,orderKey,refund);
                var refundCount=await db.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey});
                Assert.AreEqual(1,refundCount);
                return (funds,refundCount);
            }

            async Task<object> ReadFrozenBalanceAsync()
            {
                var balance=await db.QuerySingleAsync<GardenHeldFunds>("""
                    SELECT o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Held,o.RefundedAmount AS Refunded,
                        (SELECT coalesce(sum(Amount),0) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id) AS Recognized,
                        (SELECT count(*)::int FROM dbo.OccasionRefund WHERE OrderId=o.Id) AS RefundRequests
                    FROM dbo.ShopOrder o WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey});
                Assert.AreEqual(new GardenHeldFunds(total,refundable,0m,earned,0),balance);
                await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,0m);
                return new{asOf=clock.GetUtcNow(),balance,channelRefunded=0m};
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
                var postings=await db.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM dbo.SalesDeliveryItem d JOIN dbo.SalesDelivery h ON h.Id=d.SalesDeliveryId
                    JOIN dbo.OccasionOrderLine l ON l.OrderItemId=d.ShopOrderItemId WHERE l.LineKey=@lineKey AND h.Status=1
                    """,new{lineKey});
                Assert.AreEqual(1,postings);
                return new{lineKey,slot,handoff,work,proof,postings};
            }

            string Seller(Guid lineKey)=>$"{root}/api/occasion/orders/{orderKey}/lines/{lineKey}";
            async Task<JsonElement> Visit(Guid lineKey)=>(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("lines").EnumerateArray()
                .Single(line=>line.GetProperty("lineKey").GetGuid()==lineKey);
        }

        static string Quote(Guid quoteKey)=>$"/api/hosted-shops/1/commerce/occasion-quotes/{quoteKey:D}";
        Task SaveAsync(string path,object value)=>
            File.WriteAllTextAsync(path,JsonSerializer.Serialize(value,new JsonSerializerOptions{WriteIndented=true}),Ct);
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
    private sealed record GardenSlot(Guid LineKey,DateTimeOffset StartsAt);
    private sealed record GardenPlan(Guid QuoteKey,GardenSlot[] Slots,DateTimeOffset RescheduledStart);
    private sealed record GardenOrder(GardenPlan Plan,Guid OrderKey);
    private sealed record GardenAllocation(Guid LineKey,decimal Amount);
    private sealed record GardenHeldFunds(decimal Paid,decimal Held,decimal Refunded,decimal Recognized,int RefundRequests);
}
