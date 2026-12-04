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
    public Task BoardingS27VerifiesCustodyAndRefundsUnservedDaysBeforeExpiry()=>VerifyTradeAsync("S27",0);

    [TestMethod]
    public Task S27ListingTrialChecksOutAndVerifiesBoardingPickupOnThreePlatforms()=>VerifyTradeAsync("S27",0,listingTrial:true);

    [TestMethod]
    public Task BoardingS27FulfillmentScreensAuthorizeIntakeAndReturnOnThreePlatforms() =>
        VerifyTradeAsync("S27", 0, listingTrial: true, fulfillmentUi: true);

    [TestMethod]
    public Task BoardingS27NativePickupRequiresLiveGrantAndTransferPhotos() =>
        VerifyTradeAsync("S27", 0, listingTrial: true, fulfillmentUi: true, boardingNativePhotos: true);

    [TestMethod]
    public Task BoardingS27AfterSaleOnThreePlatforms() =>
        VerifyTradeAsync("S27", 0, listingTrial: true, fulfillmentUi: true, afterSaleScreens: true);

    private async Task VerifyBoardingAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool listingTrial,string? fulfillmentClockKey,bool boardingNativePhotos,bool afterSaleScreens)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string sellerQuotes=root+"/api/occasion/quotes";
        const decimal rate=80.01m;
        const decimal total=320.04m;
        const decimal earned=160.02m;
        const decimal expectedRefund=160.02m;
        const string title="四天小型犬寄养";
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var pickupPerson=OtherOwner;
        var intakePhoto = await PhotoFixtureAsync("Intake.png");
        var returnPhoto = await PhotoFixtureAsync("Return.jpg");
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code=="S27");
        var fields=template.Fields.Where(field=>field.Required).ToDictionary(field=>field.Key,Sample);
        fields["description"]="一只小型犬的四天寄养";
        fields["scope"]="对授权标记对应的一只小型犬提供寄养、定量喂食和清洁";
        fields["authorization"]="由本单承办人员照护，归还由客户本人或已授权的代接人签收";
        fields["days"]="4";
        fields["daily_fee"]="80.01";
        fields["review_days"]="1";
        fields["handover"]="接收核对宠物标记、原有状况和随身用品，归还仍按原清单验收";
        fields["cancel"]="记录提前归还时间，只结算完整且核对的寄养日";
        var draftKey=Guid.NewGuid();
        var draft=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey}",Owner,new SaveListingEditDraft("S27",template.Version,title,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength(),draft.GetProperty("missingFields").ToString());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S27"]=draftKey.ToString("D");
        var now=clock.GetUtcNow();
        var localOffset=TimeSpan.FromHours(8);
        var firstStart=new DateTimeOffset(now.ToOffset(localOffset).Date.AddDays(1).AddHours(9),localOffset).ToUniversalTime();
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        if(listingTrial)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            var plans=new Dictionary<string,BoardingPlan>();
            if (!boardingNativePhotos) plans["web"] = await OfferAsync(firstStart,checkPricing:true);
            plans["windows"] = await OfferAsync(firstStart.AddDays(5),checkPricing:boardingNativePhotos);
            plans["android"] = await OfferAsync(firstStart.AddDays(10),checkPricing:false);
            await PlaceOrdersAsync(artifacts!,plans);
            foreach(var (platform,plan) in plans)
            {
                clock.Set(now);
                if (fulfillmentClockKey is not null && platform == "windows")
                    await RunSampleNativeAsync(api, actors["merchant"].Token, actors["customer"].Token, "windows,android");
                var path=platform=="web"?Path.Combine(artifacts!,"web","order.json"):Path.Combine(artifacts!,platform,"S27","order.json");
                var placed=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path,Ct));
                Assert.AreEqual(draftKey,placed.GetProperty("draftKey").GetGuid());
                Assert.AreEqual(total,placed.GetProperty("total").GetDecimal());
                var orderKey=placed.GetProperty("orderKey").GetGuid();
                var quote=await Read(HttpMethod.Get,Quote(plan.QuoteKey),buyer);
                Assert.AreEqual(JsonValueKind.String,quote.GetProperty("approvedAt").ValueKind);
                var evidence = fulfillmentClockKey is null
                    ? await VerifyAsync(plan,orderKey,platform!="web",platform=="android",disputeBeforeReturn:false)
                    : await VerifyScreensAsync(plan, orderKey, platform);
                await SaveAsync(Path.Combine(artifacts!,platform+"-processing.json"),evidence);
            }
        }
        else
        {
            await BookAndVerifyAsync(firstStart,disputed:false);
            clock.Set(now);
            await BookAndVerifyAsync(firstStart.AddDays(5),disputed:true);
        }

        async Task<BoardingPlan> OfferAsync(DateTimeOffset start,bool checkPricing)
        {
            var due=start.AddDays(4);
            var days=Enumerable.Range(0,4).Select(day=>new BoardingDay(Guid.NewGuid(),start.AddDays(day),start.AddDays(day+1))).ToArray();
            var lines=days.Select(day=>new{day.LineKey,kind="BoardingDay",terms="同一只小型犬的完整照护日",
                worker=Owner,day.StartsAt,day.EndsAt,units=1,unitPrice=rate}).ToArray();
            var quoteKey=Guid.NewGuid();
            var offer=new{quoteKey,category="S27",buyer,title,location="隔离寄养门店",dueAt=due,draftKey,lines};
            if(checkPricing)
            {
                await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.NotFound,offer with{draftKey=Guid.NewGuid()});
                await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=lines[..3]});
                await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{lines[0] with{unitPrice=rate+1},lines[1],lines[2],lines[3]}});
            }
            Assert.AreEqual(total,(await Read(HttpMethod.Post,sellerQuotes,Owner,offer)).GetProperty("total").GetDecimal());
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",outsider,HttpStatusCode.NotFound,new{expectedTotal=total});
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=total-0.01m});
            return new(quoteKey,start,due,days);
        }

        async Task BookAndVerifyAsync(DateTimeOffset start,bool disputed)
        {
            var plan=await OfferAsync(start,checkPricing:true);
            var orderKey=Guid.NewGuid();
            var quotePath=Quote(plan.QuoteKey);
            var checkout=new{requestId=orderKey,expectedTotal=total};
            await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
            await Read(HttpMethod.Post,quotePath+"/approve",buyer,new{expectedTotal=total});
            await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
            var evidence=await VerifyAsync(plan,orderKey,delegatePickup:disputed,disputed:disputed,disputeBeforeReturn:disputed);
            if(!string.IsNullOrWhiteSpace(artifacts))
            {
                Directory.CreateDirectory(artifacts);
                await SaveAsync(Path.Combine(artifacts,disputed?"S27-dispute-refund.json":"S27-early-return.json"),evidence);
            }
        }

        async Task PlaceOrdersAsync(string directory,Dictionary<string,BoardingPlan> plans)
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
            if (!boardingNativePhotos)
                await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
                {
                    ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code="S27",draftKey,quote=plans["web"].QuoteKey,revision,total,cover,quantity=1})
                },listingWorkspace:true);
            await SaveAsync(Path.Combine(directory,"web-receipts.json"),new[]{new{code="S27",draftKey,templateVersion=template.Version,
                second=image,trial=new{windows=plans["windows"].QuoteKey,android=plans["android"].QuoteKey}}});
            if (fulfillmentClockKey is null)
                await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
        }

        async Task<object> VerifyScreensAsync(BoardingPlan plan, Guid orderKey, string platform)
        {
            var pending = await Read(HttpMethod.Post, $"{root}/commerce/payment/{orderKey:D}", buyer);
            await pay(pending, orderKey);
            var orderRoute = $"{root}/commerce/occasion-orders/{orderKey:D}";
            var boarding = orderRoute + "/boarding";
            var dispute = $"{root}/commerce/orders/{orderKey:D}/dispute";
            var review = $"{root}/api/occasion-review/{orderKey:D}";
            var attended = plan.Days[..2];
            var allocations = (await db.QueryAsync<BoardingAllocation>("""
                SELECT l.LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrder o JOIN dbo.OccasionOrderLine l ON l.OrderId=o.Id
                JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId WHERE o.ShopOrderKey=@orderKey
                """, new { orderKey })).ToDictionary(item => item.LineKey, item => item.Amount);
            Assert.AreEqual(4, allocations.Count);
            Assert.IsTrue(allocations.Values.All(value => value == rate));
            var delegated = platform == "web" && !afterSaleScreens || boardingNativePhotos;
            var shortExpiry = attended[1].EndsAt.AddMinutes(1);
            var evidenceFolder = Path.Combine(artifacts!, platform, "fulfillment");
            var timed = new { clockKey = fulfillmentClockKey, intakeAt = plan.Start.AddMinutes(-10), pet = Guid.NewGuid(), days = attended,
                pickup = delegated ? (Guid?)pickupPerson : null, pickupToken = boardingNativePhotos ? actors["pickup"].Token : null,
                shortExpiry, shortExpiryLocal = shortExpiry.ToOffset(localOffset).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                afterSale = afterSaleScreens, reviewerToken = afterSaleScreens && platform != "web" ? actors["reviewer"].Token : null };
            await Expect(HttpMethod.Get, boarding, outsider, HttpStatusCode.NotFound);
            await RunTimedFulfillmentScreensAsync(api, actors, "S27", platform, orderKey, evidenceFolder, timed);
            var custody = await Read(HttpMethod.Get, boarding, buyer);
            Assert.AreEqual(timed.pet, custody.GetProperty("petKey").GetGuid());
            Assert.AreEqual(JsonValueKind.String, custody.GetProperty("intakeConfirmedAt").ValueKind);
            Assert.AreEqual(delegated ? pickupPerson : buyer, custody.GetProperty("returnConfirmedBy").GetGuid());
            Assert.AreNotEqual(custody.GetProperty("intakeEvidenceKey").GetGuid(), custody.GetProperty("returnEvidenceKey").GetGuid());
            var intakeKey = custody.GetProperty("intakeKey").GetGuid();
            var returnKey = custody.GetProperty("returnKey").GetGuid();
            var intakePath = $"{boarding}/transfers/{intakeKey:D}/photo";
            var returnPath = $"{boarding}/transfers/{returnKey:D}/photo";
            var intakeSaved = await VerifyPhotoAsync(intakePath, buyer, intakePhoto, "image/png");
            var returnSaved = await VerifyPhotoAsync(returnPath, buyer, returnPhoto, "image/jpeg");
            var encrypted = await db.QueryAsync<(Guid Transfer, byte[] Content, string Digest)>("""
                SELECT p.TransferKey,p.ProtectedContent,p.Digest FROM dbo.OccasionBoardingTransferPhoto p
                JOIN dbo.ShopOrder o ON o.Id=p.OrderId
                WHERE o.ShopOrderKey=@orderKey AND p.TransferKey IN (@intakeKey,@returnKey)
                """, new { orderKey, intakeKey, returnKey });
            Assert.AreEqual(2, encrypted.Count());
            foreach (var record in encrypted)
            {
                var expected = record.Transfer == intakeKey ? intakePhoto : returnPhoto;
                Assert.IsFalse(expected.SequenceEqual(record.Content));
                Assert.AreEqual(Convert.ToHexStringLower(SHA256.HashData(expected)), record.Digest);
            }
            await Expect(HttpMethod.Get, returnPath, outsider, HttpStatusCode.NotFound);
            if (!afterSaleScreens) await Expect(HttpMethod.Get, $"{review}/boarding/transfers/{returnKey:D}/photo", Admin, HttpStatusCode.NotFound);
            JsonElement? pickupChecks = null;
            if (boardingNativePhotos)
            {
                var checks = Path.Combine(evidenceFolder, platform, "S27", "pickup-checks.json");
                pickupChecks = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(checks, Ct));
                Assert.AreEqual(returnKey, pickupChecks.Value.GetProperty("signedTransfer").GetGuid());
                await Expect(HttpMethod.Get, intakePath, pickupPerson, HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get, returnPath, pickupPerson, HttpStatusCode.NotFound);
                var pickupRoute = $"{boarding}/return/{returnKey:D}/pickup";
                await VerifyPhotoAsync(pickupRoute + "/photo", pickupPerson, returnPhoto, "image/jpeg");
                var current = clock.GetUtcNow();
                clock.Set(plan.Due);
                await Expect(HttpMethod.Get, pickupRoute, pickupPerson, HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get, pickupRoute + "/photo", pickupPerson, HttpStatusCode.NotFound);
                await Expect(HttpMethod.Post, pickupRoute, pickupPerson, HttpStatusCode.NotFound);
                clock.Set(current);
            }
            var reports = new List<JsonElement>();
            foreach (var day in attended)
                reports.Add(await Read(HttpMethod.Get, $"{orderRoute}/lines/{day.LineKey:D}/proof", buyer));
            if (afterSaleScreens)
            {
                var snapshot = await Read(HttpMethod.Get,$"{dispute}/workspace",buyer);
                Assert.AreEqual(0m,snapshot.GetProperty("frozen").GetDecimal());
                Assert.AreEqual(expectedRefund,snapshot.GetProperty("approvedRefund").GetDecimal());
                Assert.AreEqual(JsonValueKind.String,snapshot.GetProperty("refundedAt").ValueKind);
                Assert.IsTrue(snapshot.GetProperty("closed").GetBoolean());
                var statements=snapshot.GetProperty("evidence").EnumerateArray().ToArray();
                Assert.AreEqual(2,statements.Length);
                Assert.AreEqual(returnKey,statements.Single(item=>item.GetProperty("party").GetString()=="buyer").GetProperty("photoTransferKey").GetGuid());
                Assert.AreEqual(intakeKey,statements.Single(item=>item.GetProperty("party").GetString()=="merchant").GetProperty("photoTransferKey").GetGuid());
                await Expect(HttpMethod.Get,$"{dispute}/workspace",outsider,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,$"{root}/api/order-dispute-review/{orderKey:D}/workspace",Owner,HttpStatusCode.Forbidden);
                await VerifyPhotoAsync($"{review}/boarding/transfers/{intakeKey:D}/photo", Admin, intakePhoto, "image/png");
                await VerifyPhotoAsync($"{review}/boarding/transfers/{returnKey:D}/photo", Admin, returnPhoto, "image/jpeg");
                var finalFunds = await Funds(orderKey);
                Assert.AreEqual(total,finalFunds.Paid);
                Assert.AreEqual(earned,finalFunds.Earned);
                Assert.AreEqual(expectedRefund,finalFunds.Amount);
                Assert.AreEqual(0m,finalFunds.Residual);
                await VerifyGatewayRefundAsync(gateway,finalFunds.PaymentKey,orderKey,expectedRefund);
                var postedRefundCount = await db.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                    """,new { orderKey });
                Assert.AreEqual(1,postedRefundCount);
                return new { category="S27",draftKey,plan.QuoteKey,orderKey,plan.Days,custody,reports,allocations,
                    photos=new { intake=intakeSaved,returned=returnSaved },snapshot, funds=finalFunds,refundCount=postedRefundCount };
            }
            clock.Set(plan.Days[2].EndsAt);
            await Expect(HttpMethod.Post, $"{boarding}/days/{plan.Days[2].LineKey:D}", Owner, HttpStatusCode.Conflict, Daily());
            var caseId = (await Read(HttpMethod.Post, dispute, buyer, new { reason = "只寄养两天，核对未使用的两天退款" })).GetProperty("id").GetGuid();
            var frozen = (await Funds(orderKey)).Residual;
            Assert.AreEqual(expectedRefund, frozen);
            await Expect(HttpMethod.Post, orderRoute + "/settle", buyer, HttpStatusCode.Conflict);
            await VerifyPhotoAsync($"{review}/boarding/transfers/{intakeKey:D}/photo", Admin, intakePhoto, "image/png");
            await VerifyPhotoAsync($"{review}/boarding/transfers/{returnKey:D}/photo", Admin, returnPhoto, "image/jpeg");
            var payment = await Funds(orderKey);
            await VerifyGatewayRefundAsync(gateway, payment.PaymentKey, orderKey, 0m);
            var buyerEvidence = Guid.NewGuid();
            var merchantEvidence = Guid.NewGuid();
            await Read(HttpMethod.Post, dispute + "/evidence", buyer, new { requestId = buyerEvidence, statement = "已核对归还签收，只使用两个寄养日。" });
            await Read(HttpMethod.Post, $"{root}/api/order-disputes/{orderKey:D}/evidence", Owner,
                new { requestId = merchantEvidence, statement = "可按本单接管和归还记录核对两日照护及回执。" });
            var decision = new { retain = attended.Select(day => day.LineKey).ToArray(), reason = "核对两次验收和归还凭据，未履约两日按成交分摊退款。",
                checkedTransfers = new[] { intakeKey, returnKey } };
            await Expect(HttpMethod.Post, review + "/resolve", Owner, HttpStatusCode.Forbidden, decision);
            await Expect(HttpMethod.Post, review + "/resolve", Admin, HttpStatusCode.Conflict,
                decision with { retain = [..decision.retain, plan.Days[2].LineKey] });
            var settlement = await Read(HttpMethod.Post, review + "/resolve", Admin, decision);
            await WaitForRefund(settlement);
            var refundKey = settlement.GetProperty("refundKey").GetGuid();
            Assert.AreEqual(refundKey, (await Read(HttpMethod.Post, review + "/resolve", Admin, decision)).GetProperty("refundKey").GetGuid());
            var closePath = $"{root}/api/order-dispute-review/{orderKey:D}/refund";
            for (var attempt = 0; attempt < 2; attempt++)
                Assert.AreEqual("closed", (await Read(HttpMethod.Post, closePath, Admin, new { refundKey })).GetProperty("state").GetString());
            var funds = await Funds(orderKey);
            Assert.AreEqual(total, funds.Paid);
            Assert.AreEqual(earned, funds.Earned);
            Assert.AreEqual(expectedRefund, funds.Amount);
            Assert.AreEqual(0m, funds.Residual);
            await VerifyGatewayRefundAsync(gateway, funds.PaymentKey, orderKey, expectedRefund);
            var refundCount = await db.ExecuteScalarAsync<int>("""
                SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                """, new { orderKey });
            Assert.AreEqual(1, refundCount);
            return new { category = "S27", draftKey, plan.QuoteKey, orderKey, plan.Days, custody, reports, allocations,
                photos = new { intake = intakeSaved, returned = returnSaved }, pickupChecks,
                caseId, buyerEvidence, merchantEvidence, frozen, reviewer = Admin, settlement, funds, refundCount };

            async Task<object> VerifyPhotoAsync(string path, Guid actor, byte[] expected, string mime)
            {
                using var response = await SendAsync(api, HttpMethod.Get, path, actor);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
                Assert.AreEqual(mime, response.Content.Headers.ContentType?.MediaType);
                var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
                CollectionAssert.AreEqual(expected, bytes);
                if (actor == buyer)
                {
                    var directory = Path.Combine(artifacts!, platform, "photos");
                    Directory.CreateDirectory(directory);
                    await File.WriteAllBytesAsync(Path.Combine(directory, mime == "image/png" ? "intake.png" : "return.jpg"), bytes, Ct);
                }
                return new { mediaType = mime, bytes = bytes.Length, digest = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
            }
        }

        async Task<object> VerifyAsync(BoardingPlan plan,Guid orderKey,bool delegatePickup,bool disputed,bool disputeBeforeReturn)
        {
            var (quoteKey,start,due,days)=plan;
            var orderPath=$"{root}/commerce/occasion-orders/{orderKey:D}";
            var boarding=orderPath+"/boarding";
            var pending=await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer);
            await pay(pending,orderKey);
            Assert.AreEqual(quoteKey,(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("quoteKey").GetGuid());
            var allocations=(await db.QueryAsync<BoardingAllocation>("""
                SELECT l.LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrder o JOIN dbo.OccasionOrderLine l ON l.OrderId=o.Id
                JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey})).ToDictionary(item=>item.LineKey,item=>item.Amount);
            CollectionAssert.AreEqual(new[]{rate,rate,rate,rate},days.Select(day=>allocations[day.LineKey]).ToArray());

            var petKey=Guid.NewGuid();
            var authority=new{authorizationKey=Guid.NewGuid(),petKey,scope="授权该店承办人在约定寄养期照护本犬，按本单授权归还",authorizedUntil=due};
            var intake=new{key=Guid.NewGuid(),petKey,condition="右耳原有小缺口，精神正常，交接蓝色航空箱和一袋犬粮",evidenceKey=Guid.NewGuid(),
                photoMediaType="image/png",photoContent=intakePhoto};
            clock.Set(start.AddMinutes(-10));
            await Expect(HttpMethod.Post,boarding+"/intake",Owner,HttpStatusCode.Conflict,intake);
            await Expect(HttpMethod.Post,boarding+"/authorization",Owner,HttpStatusCode.NotFound,authority);
            await Expect(HttpMethod.Post,boarding+"/authorization",buyer,HttpStatusCode.Conflict,authority with{authorizedUntil=due.AddDays(-1)});
            await Read(HttpMethod.Post,boarding+"/authorization",buyer,authority);
            await Expect(HttpMethod.Get,boarding,outsider,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,boarding+"/intake",Owner,HttpStatusCode.Conflict,
                intake with { photoContent=(byte[]?)null,photoMediaType=(string?)null });
            await Expect(HttpMethod.Post,boarding+"/intake",Owner,HttpStatusCode.BadRequest,
                intake with { photoContent=new byte[]{1,2,3} });
            await Expect(HttpMethod.Post,boarding+"/intake",Owner,HttpStatusCode.Conflict,intake with{petKey=Guid.NewGuid()});
            await Read(HttpMethod.Post,boarding+"/intake",Owner,intake);
            var inspection=await Read(HttpMethod.Get,boarding,buyer);
            Assert.AreEqual(intake.condition,inspection.GetProperty("intakeCondition").GetString());
            Assert.AreEqual(intake.evidenceKey,inspection.GetProperty("intakeEvidenceKey").GetGuid());
            await Expect(HttpMethod.Post,$"{boarding}/intake/{intake.key}/confirm",Owner,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,$"{boarding}/intake/{Guid.NewGuid()}/confirm",buyer,HttpStatusCode.Conflict);
            await Read(HttpMethod.Post,$"{boarding}/intake/{intake.key}/confirm",buyer);
            await Expect(HttpMethod.Post,$"{boarding}/days/{days[0].LineKey}",Owner,HttpStatusCode.Conflict,Daily());

            clock.Set(days[0].EndsAt);
            var first=await Report(days[0].LineKey,accept:true);
            var beforeReturn=await Funds(orderKey);
            Assert.AreEqual(total,beforeReturn.Residual);
            Guid? caseId=null;
            var dispute=$"{root}/commerce/orders/{orderKey}/dispute";
            var review=$"{root}/api/occasion-review/{orderKey}";
            if(disputeBeforeReturn)
            {
                await Expect(HttpMethod.Get,review+"/boarding",Admin,HttpStatusCode.NotFound);
                caseId=(await Read(HttpMethod.Post,dispute,buyer,new{reason="待核对提前归还状态与第二日照护记录"})).GetProperty("id").GetGuid();
            }

            clock.Set(days[1].EndsAt);
            var second=await Report(days[1].LineKey,accept:!disputeBeforeReturn);
            if(disputeBeforeReturn) await Expect(HttpMethod.Post,$"{orderPath}/lines/{days[1].LineKey}/accept",buyer,HttpStatusCode.Conflict,
                new{proofKey=second.GetProperty("proofKey").GetGuid()});
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            var returned=new{key=Guid.NewGuid(),petKey,condition="标记吻合，右耳原有小缺口无变化，航空箱及剩余犬粮已归还",
                evidenceKey=Guid.NewGuid(),pickupAuthorizationKey=(Guid?)null,photoMediaType="image/jpeg",photoContent=returnPhoto};
            await Expect(HttpMethod.Post,boarding+"/return",Owner,HttpStatusCode.Conflict,returned with{petKey=Guid.NewGuid()});
            await Expect(HttpMethod.Post,boarding+"/return",Owner,HttpStatusCode.Conflict,returned with{evidenceKey=intake.evidenceKey});
            JsonElement? authorizedPickup=null,pickupReceipt=null;
            Guid? revokedPickup=null,withdrawnReturn=null;
            if(delegatePickup)
            {
                var grantPath=boarding+"/pickup-authorization";
                var grant=new{authorizationKey=Guid.NewGuid(),delegatePersonId=pickupPerson,authorizedUntil=due};
                await Expect(HttpMethod.Post,grantPath,Owner,HttpStatusCode.NotFound,grant);
                await Expect(HttpMethod.Post,grantPath,buyer,HttpStatusCode.Conflict,grant with{delegatePersonId=outsider});
                await Expect(HttpMethod.Post,grantPath,buyer,HttpStatusCode.Conflict,grant with{authorizedUntil=clock.GetUtcNow().AddMinutes(-1)});
                await Expect(HttpMethod.Post,grantPath,buyer,HttpStatusCode.Conflict,grant with{delegatePersonId=Owner});
                await Read(HttpMethod.Post,grantPath,buyer,grant);
                var withdrawn=returned with{key=Guid.NewGuid(),evidenceKey=Guid.NewGuid(),pickupAuthorizationKey=(Guid?)grant.authorizationKey};
                await Read(HttpMethod.Post,boarding+"/return",Owner,withdrawn);
                await Read(HttpMethod.Delete,$"{grantPath}/{grant.authorizationKey:D}",buyer);
                await Expect(HttpMethod.Post,$"{boarding}/return/{withdrawn.key:D}/pickup",pickupPerson,HttpStatusCode.NotFound);
                revokedPickup=grant.authorizationKey;
                withdrawnReturn=withdrawn.key;
                grant=grant with{authorizationKey=Guid.NewGuid()};
                authorizedPickup=await Read(HttpMethod.Post,grantPath,buyer,grant);
                Assert.AreEqual(pickupPerson,authorizedPickup.Value.GetProperty("delegatePersonId").GetGuid());
                returned=returned with{pickupAuthorizationKey=(Guid?)grant.authorizationKey};
                await Expect(HttpMethod.Get,boarding,pickupPerson,HttpStatusCode.NotFound);
            }
            await Read(HttpMethod.Post,boarding+"/return",Owner,returned);
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,$"{boarding}/return/{returned.key}/confirm",Owner,HttpStatusCode.NotFound);
            if(delegatePickup)
            {
                var pickup=$"{boarding}/return/{returned.key:D}/pickup";
                var wrongOrder=$"{root}/commerce/occasion-orders/{Guid.NewGuid():D}/boarding/return/{returned.key:D}/pickup";
                await Expect(HttpMethod.Post,$"{boarding}/return/{returned.key:D}/confirm",buyer,HttpStatusCode.Conflict);
                await Expect(HttpMethod.Post,pickup,Owner,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,pickup,Admin,HttpStatusCode.Forbidden);
                await Expect(HttpMethod.Get,wrongOrder,pickupPerson,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,wrongOrder+"/photo",pickupPerson,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Post,wrongOrder,pickupPerson,HttpStatusCode.NotFound);
                var offer=await Read(HttpMethod.Get,pickup,pickupPerson);
                Assert.AreEqual(petKey,offer.GetProperty("petKey").GetGuid());
                Assert.AreEqual(returned.condition,offer.GetProperty("condition").GetString());
                Assert.IsFalse(offer.TryGetProperty("intakeCondition",out _));
                pickupReceipt=await Read(HttpMethod.Post,pickup,pickupPerson);
                Assert.AreEqual(returned.evidenceKey,pickupReceipt.Value.GetProperty("evidenceKey").GetGuid());
                await Read(HttpMethod.Post,pickup,pickupPerson);
                await Expect(HttpMethod.Post,orderPath+"/settle",pickupPerson,HttpStatusCode.NotFound);
            }
            else
            {
                await Expect(HttpMethod.Post,$"{boarding}/return/{returned.key:D}/pickup",pickupPerson,HttpStatusCode.NotFound);
                await Read(HttpMethod.Post,$"{boarding}/return/{returned.key}/confirm",buyer);
            }
            var checkedReturn=await Read(HttpMethod.Get,boarding,buyer);
            Assert.AreEqual(returned.condition,checkedReturn.GetProperty("returnCondition").GetString());
            Assert.AreEqual(returned.evidenceKey,checkedReturn.GetProperty("returnEvidenceKey").GetGuid());
            Assert.AreEqual(delegatePickup?pickupPerson:buyer,checkedReturn.GetProperty("returnConfirmedBy").GetGuid());
            if(disputed && !disputeBeforeReturn)
            {
                await Expect(HttpMethod.Get,review+"/boarding",Admin,HttpStatusCode.NotFound);
                caseId=(await Read(HttpMethod.Post,dispute,buyer,new{reason="已接回宠物，核对未用两日的退款"})).GetProperty("id").GetGuid();
            }
            // A completed clock interval after return cannot be converted into a paid care day.
            clock.Set(days[2].EndsAt);
            await Expect(HttpMethod.Post,$"{boarding}/days/{days[2].LineKey}",Owner,HttpStatusCode.Conflict,Daily());

            var frozen=(await Funds(orderKey)).Residual;
            Assert.AreEqual(disputeBeforeReturn?total:allocations[days[2].LineKey]+allocations[days[3].LineKey],frozen);
            await VerifyGatewayRefundAsync(gateway,beforeReturn.PaymentKey,orderKey,0m);
            JsonElement settlement;
            Guid? buyerEvidence=null,merchantEvidence=null;
            if(disputed)
            {
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                Assert.AreEqual(returned.key,(await Read(HttpMethod.Get,review+"/boarding",Admin)).GetProperty("returnKey").GetGuid());
                buyerEvidence=Guid.NewGuid();
                merchantEvidence=Guid.NewGuid();
                await Read(HttpMethod.Post,dispute+"/evidence",buyer,new{requestId=buyerEvidence,statement="已接回宠物，确认两日照护，剩余两天未使用"});
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,new{requestId=merchantEvidence,statement="提交原状及归还对照，按两日结算"});
                var decision=new{retain=new[]{days[0].LineKey,days[1].LineKey},reason="核对照护报告和双方归还凭据，按完成的两日结算",
                    checkedTransfers=new[]{intake.key,returned.key}};
                await Expect(HttpMethod.Post,review+"/resolve",Admin,HttpStatusCode.Conflict,decision with{retain=new[]{days[2].LineKey}});
                if(!disputeBeforeReturn)
                    await Expect(HttpMethod.Post,review+"/resolve",Admin,HttpStatusCode.Conflict,decision with{retain=new[]{days[0].LineKey}});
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
            var refundCount=await db.ExecuteScalarAsync<int>("""
                SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey});
            Assert.AreEqual(1,refundCount);
            return new{category="S27",draftKey,quoteKey,orderKey,days,authority,first,second,allocations,
                custody=checkedReturn,authorizedPickup,pickupReceipt,revokedPickup,withdrawnReturn,frozen,caseId,buyerEvidence,merchantEvidence,
                settlement,funds,refundCount};

            async Task<JsonElement> Report(Guid line,bool accept)
            {
                var daily=Daily();
                await Read(HttpMethod.Post,$"{boarding}/days/{line}",Owner,daily);
                await Expect(HttpMethod.Post,$"{boarding}/days/{line}",Owner,HttpStatusCode.Conflict,daily);
                var path=$"{orderPath}/lines/{line}";
                if(accept) await Read(HttpMethod.Post,path+"/accept",buyer,new{daily.ProofKey});
                var evidence=await Read(HttpMethod.Get,path+"/proof",buyer);
                Assert.AreEqual(daily.ProofKey,evidence.GetProperty("proofKey").GetGuid());
                Assert.AreEqual(daily.EvidenceKey.ToString("D"),evidence.GetProperty("receiptReference").GetString());
                Assert.AreEqual($"喂养：{daily.Feeding}\n照护：{daily.Care}\n状态：{daily.Condition}",evidence.GetProperty("evidence").GetString());
                return evidence;
            }
        }

        async Task WaitForRefund(JsonElement settlement)
        {
            var refundKey=settlement.GetProperty("refundKey").GetGuid();
            await wait(async()=>await db.ExecuteScalarAsync<bool>(
                "SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
        }
        static BoardingDailyTestInput Daily()=>new(Guid.NewGuid(),"定量供应犬粮和饮用水","清洁休息区并安排日常活动",
            "进食、活动与入店对照无变化",Guid.NewGuid());
        static string Quote(Guid quoteKey)=>$"/api/hosted-shops/1/commerce/occasion-quotes/{quoteKey:D}";
        Task SaveAsync(string path,object evidence)=>
            File.WriteAllTextAsync(path,JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}),Ct);
        async Task<byte[]> PhotoFixtureAsync(string name)
        {
            await using var stream = typeof(ShopOperationsRouteTests).Assembly.GetManifestResourceStream($"BoardingFixtures.{name}")!;
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, Ct);
            return bytes.ToArray();
        }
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
    private sealed record BoardingPlan(Guid QuoteKey,DateTimeOffset Start,DateTimeOffset Due,BoardingDay[] Days);
    private sealed record BoardingDay(Guid LineKey,DateTimeOffset StartsAt,DateTimeOffset EndsAt);
    private sealed record BoardingAllocation(Guid LineKey,decimal Amount);
}
