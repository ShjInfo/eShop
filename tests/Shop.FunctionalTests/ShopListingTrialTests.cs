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
    public Task G08ListingTrialChecksOutAndCollectsOnThreePlatforms()=>VerifyTradeAsync("G08",1,listingTrial:true);

    [TestMethod]
    public Task G08ListingTrialRefundsOneOfTwoPlates()=>VerifyTradeAsync("G08",1,listingTrial:true,shortPickup:true);

    [TestMethod]
    public Task G08MissingPlateAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("G08",1,listingTrial:true,shortPickup:true,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task G09ListingTrialConfirmsMealComponentOnThreePlatforms()=>VerifyTradeAsync("G09",1,listingTrial:true);

    [TestMethod]
    public Task G09ListingTrialRefundsOmittedSideAtLockedAllocation()=>VerifyTradeAsync("G09",1,listingTrial:true,shortPickup:true);

    [TestMethod]
    public Task G09MissingSideAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("G09",1,listingTrial:true,shortPickup:true,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task G10ListingTrialChecksOutAndCollectsOnThreePlatforms()=>VerifyTradeAsync("G10",1,listingTrial:true);

    [TestMethod]
    public Task G10ListingTrialRefundsWrongPackagingAfterRefusal()=>VerifyTradeAsync("G10",1,listingTrial:true,wrongHandoff:true);

    [TestMethod]
    public Task G10WrongPackagingAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("G10",1,listingTrial:true,wrongHandoff:true,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task G11ListingTrialChecksOutAndCollectsOnThreePlatforms()=>VerifyTradeAsync("G11",1,listingTrial:true);

    [TestMethod]
    public Task G11ListingTrialRefundsThreeMissingDumplingsAtLockedAllocation()=>VerifyTradeAsync("G11",1,listingTrial:true,shortPickup:true);

    [TestMethod]
    public Task G11ListingTrialRefundsColdDumplingsAfterRefusal()=>VerifyTradeAsync("G11",1,listingTrial:true,wrongHandoff:true);

    [TestMethod]
    public Task G11ShortPickupAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("G11",1,listingTrial:true,shortPickup:true,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task G11WrongServingAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("G11",1,listingTrial:true,wrongHandoff:true,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task S19ListingTrialQuotesAndRefundsOnThreePlatforms()=>VerifyTradeAsync("S19",0,listingTrial:true);

    [TestMethod]
    public Task S19PerUnitAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("S19",0,listingTrial:true,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task S19ListingTrialQuotesSquareMetersAndRefundsMissingWork() => VerifyTradeAsync("S19",0,listingTrial:true,cleaningUnit:"平方米");

    [TestMethod]
    public Task S19ListingTrialQuotesNamedAreasAndRefundsMissingArea() => VerifyTradeAsync("S19",0,listingTrial:true,cleaningUnit:"区域");

    [TestMethod]
    public Task S19SquareMetersAfterSaleOnThreePlatforms() =>
        VerifyTradeAsync("S19",0,listingTrial:true,cleaningUnit:"平方米",fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task S19NamedAreasAfterSaleOnThreePlatforms() =>
        VerifyTradeAsync("S19",0,listingTrial:true,cleaningUnit:"区域",fulfillmentUi:true,afterSaleScreens:true);

    private async Task VerifyListingTrialAsync(string category,HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool shortPickup,bool wrongHandoff,string? cleaningUnit,
        string? afterSaleClockKey)
    {
        const string root="/api/hosted-shops/1";
        const string templates=root+"/api/listing-templates";
        const string commerce=root+"/commerce";
        var meal=category=="G09";
        var noodle=category=="G10";
        var dumpling=category=="G11";
        var food=category is "G08" or "G09" or "G10" or "G11";
        var buyer=actors["customer"].Person;
        var other=actors["other"].Person;
        var start=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        var pickup=start.AddHours(2);
        var draftKey=Guid.NewGuid();
        var template=(await Read(HttpMethod.Get,templates,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code==category);
        var fields=template.Fields.Where(field=>field.Required).ToDictionary(field=>field.Key,Sample);
        var cleaning=(cleaningUnit switch
        {
            "平方米"=>(Price:18.50m, Units:8, Names:new[]{"油烟机周边油污面"}, Completed:new[]{6},
                Scope:"油烟机周边油污面共 8 平方米", Acceptance:"按实测完成面积验收"),
            "区域"=>(Price:90m, Units:3, Names:new[]{"厨房","储物间","走廊"}, Completed:new[]{1,1},
                Scope:"厨房、储物间、走廊各自计价", Acceptance:"逐区域验收"),
            _=>(Price:160m, Units:2, Names:new[]{"厨房 A 油烟机","厨房 B 油烟机"}, Completed:new[]{1},
                Scope:"两台油烟机分别清洗外壳和滤网", Acceptance:"逐台核对外壳、滤网清洁情况及试机结果")
        });
        fields["description"]=template.Example;
        if(food)
        {
            fields["price"]=category switch{"G09"=>"30","G10"=>"26","G11"=>"19.99",_=>"18"};
            fields["fulfillment"]="到店自取";
            fields["ingredients"]=category switch{"G09"=>"鸡肉、大米、青菜、酱油","G10"=>"小麦面条、牛肉、青菜、大豆酱油",
                "G11"=>"猪肉、白菜、小麦面皮、大豆酱油",_=>"番茄、鸡蛋"};
            fields["allergens"]=category switch{"G09"=>"酱油含大豆","G10" or "G11"=>"含小麦和大豆",_=>"含鸡蛋"};
            fields["availability"]="本轮仅开放一个预约自取时段";
            if(meal)
            {
                fields["meal_contents"]="主菜：卤鸡 150 克\n米饭：米饭 200 克\n配菜：青菜 80 克";
                fields["meal_main_amount"]="18";
                fields["meal_rice_amount"]="8";
                fields["meal_side_amount"]="4";
            }
            else if(noodle)
            {
                fields["bowl_contents"]="面条 220 克、红烧牛肉 80 克、青菜 40 克、汤 350 毫升";
                fields["broth"]="汤面分装";
            }
            else if(dumpling)
            {
                fields["pieces_per_portion"]="12";
                fields["serving"]="热食";
            }
            else fields["dish_portion"]="每盘 300 克";
            settings["LocalCommerce:HotDishPickupAt"]=pickup.ToString("O");
            settings["LocalCommerce:HotDishCapacity"]="3";
        }
        else
        {
            fields["billing"]=cleaningUnit??"台";
            fields["unit_fee"]=cleaning.Price.ToString("F2",System.Globalization.CultureInfo.InvariantCulture);
            fields["quantity"]=cleaning.Units.ToString(System.Globalization.CultureInfo.InvariantCulture);
            fields["scope"]=cleaning.Scope;
            fields["acceptance"]=cleaning.Acceptance;
        }
        var draft=(await Read(HttpMethod.Put,$"{templates}/drafts/{draftKey}",Owner,
            new SaveListingEditDraft(category,template.Version,template.Example,fields,0))).Deserialize<ListingEditDraft>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.IsEmpty(draft.MissingFields,string.Join(", ",draft.MissingFields));
        var galleryPath=$"{templates}/galleries/draft/{draftKey}";
        var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var chosen=gallery.Samples.Single().ImageKey;
        if(!gallery.Images.Any(image=>image.ImageKey==chosen))
            gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{chosen}?revision={gallery.Revision}",Owner)).Deserialize<ListingGallery>(
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var saved=(await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,
            gallery.Images.Select(image=>image.ImageKey).ToArray(),chosen))).Deserialize<ListingGallery>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.AreEqual(chosen,saved.Images.Single(image=>image.IsPrimary).ImageKey);
        using var coverResponse=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{chosen}",Owner);
        Assert.AreEqual(HttpStatusCode.OK,coverResponse.StatusCode);
        var cover=Convert.ToHexStringLower(SHA256.HashData(await coverResponse.Content.ReadAsByteArrayAsync(Ct)));
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings[$"LocalCommerce:SampleServiceDrafts:{category}"]=draftKey.ToString("D");
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS")!;
        var platforms=(Environment.GetEnvironmentVariable("ESHOP_TEST_LISTING_TRIAL_PLATFORMS")
            ?? (afterSaleClockKey is null && (shortPickup || wrongHandoff)?"web":"web,windows,android")).Split(',');
        if(afterSaleClockKey is not null) CollectionAssert.AreEquivalent(new[]{"web","windows","android"},platforms);
        var quantity=shortPickup && category=="G08"?2:1;
        if(food) settings["LocalCommerce:HotDishCapacity"]=Math.Max(3,platforms.Length*quantity).ToString();
        TestContext.WriteLine($"Listing trial clients: {string.Join(", ",platforms)}");
        var quotes=new Dictionary<string,(Guid Key,SampleTestLine[] Lines,DateTimeOffset Due,string Terms)>();
        var unitsPerLine=cleaning.Units/cleaning.Names.Length;
        var expectedTerms=cleaningUnit is null?Array.Empty<string>():
            cleaning.Names.Select(name=>$"{name} / {unitsPerLine} {cleaningUnit}")
                .Append($"¥{fields["unit_fee"]} × {unitsPerLine}").Append(cleaning.Acceptance).ToArray();
        if(!food)
            for(var index=0;index<platforms.Length;index++)
            {
                var slot=start.AddHours(6+index*6);
                var due=slot.AddHours(3);
                var quote=Guid.NewGuid();
                var lines=cleaning.Names.Select((name,position)=>Visit(name,slot.AddMinutes(position*25))).ToArray();
                var input=new
                {
                    quoteKey=quote,category,buyer,title=draft.Title,location="隔离厨房",dueAt=due,draftKey,lines
                };
                var sellerQuotes=$"{root}/api/occasion/quotes";
                if(cleaningUnit=="区域" && index==0)
                    await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,
                        input with{lines=[lines[0] with{Units=3}]});
                var priced=await Read(HttpMethod.Post,sellerQuotes,Owner,input);
                Assert.AreEqual(cleaning.Price*cleaning.Units,priced.GetProperty("total").GetDecimal());
                var listingOffer=await Read(HttpMethod.Get,$"{commerce}/listing-trials/{category}/{draftKey:D}?quoteKey={quote:D}",buyer);
                var terms=listingOffer.GetProperty("terms").GetString()!;
                foreach(var expected in expectedTerms) Assert.Contains(expected,terms);
                quotes.Add(platforms[index],(quote,lines,due,terms));
            }
        var total=category switch{"G08"=>shortPickup?36m:18m,"G09"=>30m,"G10"=>26m,"G11"=>19.99m,_=>cleaning.Price*cleaning.Units};
        if(afterSaleClockKey is not null && !food && cleaningUnit is not null)
        {
            foreach(var platform in platforms)
            {
                clock.Set(start);
                var orderKey=Guid.NewGuid();
                var quotePath=$"{commerce}/occasion-quotes/{quotes[platform].Key:D}";
                var checkout=new{requestId=orderKey,expectedTotal=total};
                await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
                await Read(HttpMethod.Post,quotePath+"/approve",buyer,new{expectedTotal=total});
                await pay(await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout),orderKey);
                var paymentKey=await db.QuerySingleAsync<Guid>("""
                    SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                    WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                    """,new{orderKey});
                await VerifyMeasuredCleaningAsync(platform,orderKey,paymentKey,$"{commerce}/occasion-orders/{orderKey:D}");
            }
            return;
        }
        if(platforms.Contains("web"))
            await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
            {
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code=category,draftKey,quote=Quote("web"),draft.Revision,total,cover,quantity,expectedTerms},
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
            },listingWorkspace:true);
        var nativePlatforms=platforms.Where(platform=>platform!="web").ToArray();
        if(nativePlatforms.Length>0)
        {
            await File.WriteAllTextAsync(Path.Combine(artifacts,"web-receipts.json"),JsonSerializer.Serialize(new[]{
                new{code=category,draftKey,draft.TemplateVersion,second=chosen,quantity,trial=new{windows=Quote("windows"),android=Quote("android")}}
            },new JsonSerializerOptions(JsonSerializerDefaults.Web)),Ct);
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,string.Join(',',nativePlatforms));
        }
        if(shortPickup && meal)
        {
            fields["meal_main_amount"]="16";
            fields["meal_side_amount"]="6";
            var edited=await Read(HttpMethod.Put,$"{templates}/drafts/{draftKey}",Owner,
                new SaveListingEditDraft(category,template.Version,template.Example,fields,draft.Revision));
            Assert.AreEqual(6m,decimal.Parse(edited.GetProperty("fields").GetProperty("meal_side_amount").GetString()!,
                System.Globalization.CultureInfo.InvariantCulture));
        }
        if(noodle)
        {
            fields["broth"]="汤面同装";
            var edited=await Read(HttpMethod.Put,$"{templates}/drafts/{draftKey}",Owner,
                new SaveListingEditDraft(category,template.Version,template.Example,fields,draft.Revision));
            Assert.AreEqual("汤面同装",edited.GetProperty("fields").GetProperty("broth").GetString());
        }
        if(dumpling)
        {
            fields["pieces_per_portion"]="10";
            fields["serving"]="冷食";
            var edited=await Read(HttpMethod.Put,$"{templates}/drafts/{draftKey}",Owner,
                new SaveListingEditDraft(category,template.Version,template.Example,fields,draft.Revision));
            Assert.AreEqual("10",edited.GetProperty("fields").GetProperty("pieces_per_portion").GetString());
            Assert.AreEqual("冷食",edited.GetProperty("fields").GetProperty("serving").GetString());
        }
        var orderKeys=new HashSet<Guid>();
        foreach(var platform in platforms)
        {
            var receipt=JsonDocument.Parse(await File.ReadAllTextAsync(platform=="web"?Path.Combine(artifacts,platform,"order.json"):
                Path.Combine(artifacts,platform,category,"order.json"),Ct)).RootElement;
            var orderKey=receipt.GetProperty("orderKey").GetGuid();
            Assert.AreEqual(draftKey,receipt.GetProperty("draftKey").GetGuid());
            Assert.IsTrue(orderKeys.Add(orderKey));
            Assert.AreEqual(total,receipt.GetProperty("total").GetDecimal());
            if(platform!="web") Assert.AreEqual(quantity,receipt.GetProperty("quantity").GetInt32());
            var orderPath=$"{commerce}/occasion-orders/{orderKey}";
            var pending=await Read(HttpMethod.Post,$"{commerce}/payment/{orderKey}",buyer);
            Assert.AreEqual(orderKey,pending.GetProperty("requestId").GetGuid());
            var next=new{key=Guid.NewGuid(),name=meal?"蒜蓉西兰花":"青椒炒蛋",portion=meal?"80 克":"每盘 300 克",
                ingredients=meal?"西兰花、大蒜":"青椒、鸡蛋",allergens=meal?"配菜无已知过敏原，主菜仍含大豆":"含鸡蛋",component=meal?"配菜":null};
            if((category is "G08" or "G09") && !shortPickup)
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/propose-change",Owner,HttpStatusCode.Conflict,next);
            await pay(pending,orderKey);
            var paid=await db.QuerySingleAsync<Guid>("""
                SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                """,new{orderKey});
            if(wrongHandoff)
                await VerifyWrongFoodHandoffAsync(platform,orderKey,paid,orderPath);
            else if(shortPickup && dumpling)
                await VerifyShortDumplingPickupAsync(platform,orderKey,paid,orderPath);
            else if(shortPickup)
            {
                clock.Set(pickup);
                var serviceOrder=await Read(HttpMethod.Get,orderPath,buyer);
                var items=serviceOrder.GetProperty("lines").EnumerateArray().ToArray();
                Assert.HasCount(meal?3:2,items);
                var lines=items.Select(line=>line.GetProperty("lineKey").GetGuid()).ToArray();
                var missing=meal?items.Single(item=>item.GetProperty("kind").GetString()=="RiceSide"):
                    items.Single(item=>item.GetProperty("currentTerms").GetString()!.StartsWith("第 2 盘\n",StringComparison.Ordinal));
                var missingKey=missing.GetProperty("lineKey").GetGuid();
                var expectedRefund=meal?4m:18m;
                var received=lines.Where(line=>line!=missingKey).ToArray();
                Assert.AreEqual(expectedRefund,missing.GetProperty("unitPrice").GetDecimal());
                Assert.AreEqual(expectedRefund,await db.ExecuteScalarAsync<decimal>("""
                    SELECT i.NetPaidAllocation FROM dbo.ShopOrderItem i JOIN dbo.OccasionOrderLine l ON l.OrderItemId=i.Id WHERE l.LineKey=@missingKey
                    """,new{missingKey}));
                var ready=Guid.NewGuid();
                await Read(HttpMethod.Post,orderPath+"/hot-dish/ready",Owner,new{key=ready});
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,HttpStatusCode.Conflict,new{key=ready});
                JsonElement pickupRecord=default;
                foreach(var lineKey in received) pickupRecord=await Read(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,new{key=ready,lineKey});
                Assert.AreEqual(received.Length,pickupRecord.GetProperty("pickedUpQuantity").GetInt32());
                Assert.AreEqual(lines.Length,pickupRecord.GetProperty("orderedQuantity").GetInt32());
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,HttpStatusCode.Conflict,new{key=ready,lineKey=received[0]});
                if(afterSaleClockKey is not null)
                {
                    var sorted=meal?new[]{"RiceMain","RiceStaple","RiceSide"}.Select(kind=>
                        items.Single(item=>item.GetProperty("kind").GetString()==kind)).ToArray()
                        :items.OrderBy(item=>item.GetProperty("currentTerms").GetString(),StringComparer.Ordinal).ToArray();
                    var pickupProofs=new Dictionary<Guid,JsonElement>();
                    foreach(var item in sorted[..^1])
                    {
                        var key=item.GetProperty("lineKey").GetGuid();
                        var pickedProof=await Read(HttpMethod.Get,$"{orderPath}/lines/{key:D}/proof",buyer);
                        Assert.AreEqual(1,pickedProof.GetProperty("unitsDelivered").GetInt32());
                        Assert.Contains(item.GetProperty("currentTerms").GetString()!.Split('\n',2)[0],pickedProof.GetProperty("evidence").GetString()!);
                        pickupProofs.Add(key,pickedProof);
                    }
                    var pickupLines=sorted.Select(item=>
                    {
                        var key=item.GetProperty("lineKey").GetGuid();
                        var picked=pickupProofs.TryGetValue(key,out var pickedProof);
                        return new{key,label=item.GetProperty("currentTerms").GetString()!.Split('\n',2)[0],
                            amount=item.GetProperty("unitPrice").GetDecimal(),picked,proofKey=picked?(Guid?)pickedProof.GetProperty("proofKey").GetGuid():null};
                    }).ToArray();
                    var expectedAmounts=meal?new[]{18m,8m,4m}:new[]{18m,18m};
                    CollectionAssert.AreEqual(expectedAmounts,pickupLines.Select(item=>item.amount).ToArray());
                    var retained=pickupLines.Where(item=>item.picked).Select(item=>item.key).ToArray();
                    await Expect(HttpMethod.Get,$"{orderPath}/lines/{missingKey:D}/proof",buyer,HttpStatusCode.NotFound);
                    await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",Owner,HttpStatusCode.NotFound,new{key=ready,lineKey=missingKey});
                    await VerifyGatewayRefundAsync(gateway,paid,orderKey,0m);
                    var due=serviceOrder.GetProperty("dueAt").GetDateTimeOffset();
                    var output=Path.Combine(artifacts,platform,"after-sale");
                    await RunTimedFulfillmentScreensAsync(api,actors,category,platform,orderKey,output,new
                    {
                        afterSale=true,clockKey=afterSaleClockKey,due,afterDue=due.AddSeconds(1),missing=missingKey,
                        ready,pickupLines,retained,buyerToken=platform=="web"?actors["customer"].Token:null,
                        reviewerToken=platform=="web"?null:actors["reviewer"].Token
                    });
                    var salePath=$"{commerce}/orders/{orderKey:D}/dispute/workspace";
                    var reviewPath=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
                    var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                    var final=(await Read(HttpMethod.Get,salePath,buyer)).Deserialize<OrderAfterSaleView>(options)!;
                    var reviewed=(await Read(HttpMethod.Get,reviewPath,Admin)).Deserialize<OrderAfterSaleView>(options)!;
                    Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
                    Assert.AreEqual(total,final.Paid);
                    Assert.AreEqual(expectedRefund,final.ApprovedRefund);
                    Assert.AreEqual(0m,final.Frozen);
                    CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(item=>item.Party).ToArray());
                    CollectionAssert.AreEqual(pickupLines.Select(item=>item.key).ToArray(),reviewed.Lines.Select(line=>line.Key).ToArray());
                    CollectionAssert.AreEqual(expectedAmounts,reviewed.Lines.Select(line=>line.Allocation).ToArray());
                    CollectionAssert.AreEqual(retained,reviewed.Lines.Where(line=>line.MustRetain).Select(line=>line.Key).ToArray());
                    CollectionAssert.AreEqual(pickupLines.Select(item=>item.proofKey).ToArray(),reviewed.Lines.Select(line=>line.ProofKey).ToArray());
                    Assert.IsFalse(reviewed.Lines.Single(line=>line.Key==missingKey).CanRetain);
                    await Expect(HttpMethod.Get,salePath,other,HttpStatusCode.NotFound);
                    await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
                    var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                        platform=="web"?category:Path.Combine(platform,category),"after-sale-checks.json"),Ct));
                    Assert.AreEqual(expectedRefund,checks.GetProperty("expiredFreeze").GetDecimal());
                    Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
                    Assert.AreEqual(409,checks.GetProperty("blockedPickupDuringDispute").GetInt32());
                    Assert.AreEqual(final.RefundKey,checks.GetProperty("refundKey").GetGuid());
                    var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                        SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                            coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                            r.RefundKey,r.Amount,r.FundTransactionId
                        FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                        """,new{orderKey});
                    Assert.AreEqual(paid,funds.PaymentKey);
                    Assert.AreEqual(total,funds.Paid);
                    Assert.AreEqual(total-expectedRefund,funds.Earned);
                    Assert.AreEqual(expectedRefund,funds.Amount);
                    Assert.AreEqual(0m,funds.Residual);
                    Assert.AreEqual(final.RefundKey,funds.RefundKey);
                    var refundCount=await db.ExecuteScalarAsync<int>("""
                        SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                        """,new{orderKey});
                    Assert.AreEqual(1,refundCount);
                    await VerifyGatewayRefundAsync(gateway,paid,orderKey,expectedRefund);
                    await Save(platform,new{category,draftKey,cover,orderKey,pickupRecord,proof=pickupProofs[retained[0]],pickupLines,
                        undelivered=missingKey,editedSideAllocation=meal?6m:(decimal?)null,
                        final,review=reviewed,uiChecks=checks,funds,refundCount});
                    continue;
                }
                var disputePath=$"{commerce}/orders/{orderKey}/dispute";
                var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason=meal?"自取只交卤鸡和米饭，缺配菜":"自取时只交付一盘番茄炒蛋"});
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,HttpStatusCode.Conflict,new{key=ready,lineKey=missingKey});
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                var frozen=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
                Assert.AreEqual(expectedRefund,frozen);
                await VerifyGatewayRefundAsync(gateway,paid,orderKey,0);
                var buyerEvidence=new{requestId=Guid.NewGuid(),statement=meal?"柜台核对，收到卤鸡和米饭":"柜台核对，仅收到第一盘"};
                var merchantEvidence=new{requestId=Guid.NewGuid(),statement=meal?"确认配菜未交付":"确认第二盘未交付"};
                await Read(HttpMethod.Post,disputePath+"/evidence",buyer,buyerEvidence);
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,merchantEvidence);
                clock.Set(pickup.AddHours(1).AddSeconds(1));
                var review=$"{root}/api/occasion-review/{orderKey}/resolve";
                await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,new{retain=lines,reason="试图结算未交付明细"});
                var decision=new{retain=received,reason="核对双方凭据，按未交付明细的原成交实付退款"};
                await Expect(HttpMethod.Post,review,Owner,HttpStatusCode.Forbidden,decision);
                await Expect(HttpMethod.Post,review,buyer,HttpStatusCode.Forbidden,decision);
                var resolved=await Task.WhenAll(Read(HttpMethod.Post,review,Admin,decision),Read(HttpMethod.Post,review,Admin,decision));
                var refundKey=resolved[0].GetProperty("refundKey").GetGuid();
                foreach(var result in resolved)
                {
                    Assert.AreEqual(refundKey,result.GetProperty("refundKey").GetGuid());
                    Assert.AreEqual(total-expectedRefund,result.GetProperty("recognizedAmount").GetDecimal());
                    Assert.AreEqual(expectedRefund,result.GetProperty("approvedRefund").GetDecimal());
                }
                await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
                var replay=await Read(HttpMethod.Post,review,Admin,decision);
                Assert.AreEqual(refundKey,replay.GetProperty("refundKey").GetGuid());
                Assert.AreEqual(expectedRefund,replay.GetProperty("refundedAmount").GetDecimal());
                await VerifyGatewayRefundAsync(gateway,paid,orderKey,expectedRefund);
                var refunds=(await db.QueryAsync<decimal>("""
                    SELECT r.Amount FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey})).ToArray();
                CollectionAssert.AreEqual(new[]{expectedRefund},refunds);
                var confirm=$"{root}/api/order-dispute-review/{orderKey}/refund";
                var confirmations=new[]{await Read(HttpMethod.Post,confirm,Admin,new{refundKey}),await Read(HttpMethod.Post,confirm,Admin,new{refundKey})};
                foreach(var confirmation in confirmations)
                {
                    Assert.AreEqual("closed",confirmation.GetProperty("state").GetString());
                    Assert.AreEqual(refundKey,confirmation.GetProperty("refundKey").GetGuid());
                }
                var proofs=(await db.QueryAsync<Guid>("SELECT ProofKey FROM dbo.OccasionOrderLine WHERE LineKey=ANY(@received)",new{received})).ToArray();
                await Save(platform,new{category,draftKey,cover,orderKey,paymentKey=paid,total,pickup=ready,pickupRecord,proofs,items,undelivered=missingKey,
                    editedSideAllocation=meal?6m:(decimal?)null,
                    frozen,channelRefundBeforeReview=0m,disputeId=dispute.GetProperty("id").GetGuid(),buyerEvidence,merchantEvidence,
                    reviewer=Admin,decision,reviewAttempts=resolved.Append(replay),refundKey,refundCount=refunds.Length,
                    refundedByOriginalPayment=refunds.Single(),settlement=replay,confirmations,disputeState="closed"});
            }
            else if(noodle || dumpling)
            {
                var order=await Read(HttpMethod.Get,orderPath,buyer);
                var lines=order.GetProperty("lines").EnumerateArray().ToArray();
                var line=noodle?lines.Single():lines.Single(item=>item.GetProperty("kind").GetString()=="DumplingPieces");
                var lineKey=line.GetProperty("lineKey").GetGuid();
                var lockedTerms=line.GetProperty("currentTerms").GetString()!;
                Assert.AreEqual(noodle?"NoodleBowl":"DumplingPieces",line.GetProperty("kind").GetString());
                Assert.AreEqual(noodle?1:12,lines.Sum(item=>item.GetProperty("units").GetInt32()));
                Assert.AreEqual(total,lines.Sum(item=>item.GetProperty("unitPrice").GetDecimal()*item.GetProperty("units").GetInt32()));
                StringAssert.Contains(lockedTerms,noodle?"红烧牛肉 80 克":"每份件数：12 个");
                var servingTerm=noodle?"汤底交付：汤面分装":"出餐方式：热食";
                StringAssert.Contains(lockedTerms,servingTerm);
                var ready=Guid.NewGuid();
                clock.Set(pickup.AddMinutes(-16));
                var packaging=new{key=ready,packaging=noodle?"汤面分装":null,pieces=dumpling?12:(int?)null,serving=dumpling?"热食":null};
                var receive=new{key=ready,lineKey=noodle?lineKey:(Guid?)null,pieces=dumpling?12:(int?)null};
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/ready",Owner,HttpStatusCode.Conflict,packaging);
                clock.Set(pickup);
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,HttpStatusCode.Conflict,receive);
                await Read(HttpMethod.Post,orderPath+"/hot-dish/ready",Owner,packaging);
                if(noodle) await Expect(HttpMethod.Post,orderPath+"/hot-dish/refuse",buyer,HttpStatusCode.Conflict,new{key=ready});
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,HttpStatusCode.Conflict,receive with{key=Guid.NewGuid()});
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",other,HttpStatusCode.NotFound,receive);
                var picked=await Read(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,receive);
                Assert.AreEqual(noodle?1:12,picked.GetProperty("pickedUpQuantity").GetInt32());
                var delivery=await Read(HttpMethod.Get,$"{orderPath}/lines/{lineKey}/proof",buyer);
                if(noodle) Assert.AreEqual(ready,delivery.GetProperty("proofKey").GetGuid());
                var delivered=delivery.GetProperty("evidence").GetString();
                StringAssert.Contains(delivered,servingTerm);
                if(dumpling) StringAssert.Contains(delivered,"每份件数：12 个");
                var settled=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
                Assert.AreEqual(total,settled.GetProperty("recognizedAmount").GetDecimal());
                await VerifyGatewayRefundAsync(gateway,paid,orderKey,0);
                await Save(platform,new{category,draftKey,cover,orderKey,paymentKey=paid,total,lineKey,lockedTerms,
                    editedDraftPackaging=fields.GetValueOrDefault("broth"),editedDraftServing=fields.GetValueOrDefault("serving"),
                    editedDraftPortion=fields.GetValueOrDefault("pieces_per_portion"),
                    pickup=picked,delivery,settlement=settled});
            }
            else if(food)
            {
                clock.Set(pickup);
                if(meal)
                    await Expect(HttpMethod.Post,orderPath+"/hot-dish/propose-change",Owner,HttpStatusCode.Conflict,next with{component="套餐"});
                await Read(HttpMethod.Post,orderPath+"/hot-dish/propose-change",Owner,next);
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/ready",Owner,HttpStatusCode.Conflict,new{key=Guid.NewGuid()});
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/confirm-change",other,HttpStatusCode.NotFound,new{next.key});
                var proposal=await Read(HttpMethod.Get,orderPath+"/hot-dish",buyer);
                Assert.AreEqual(next.key,proposal.GetProperty("changeKey").GetGuid());
                if(meal)
                {
                    StringAssert.Contains(proposal.GetProperty("replacementTerms").GetString(),"原配菜：青菜 80 克");
                    StringAssert.Contains(proposal.GetProperty("replacementTerms").GetString(),"蒜蓉西兰花");
                }
                var confirmed=await Read(HttpMethod.Post,orderPath+"/hot-dish/confirm-change",buyer,new{next.key});
                Assert.AreEqual(next.name,confirmed.GetProperty("replacement").GetString());
                var ready=Guid.NewGuid();
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,HttpStatusCode.Conflict,new{key=ready});
                await Read(HttpMethod.Post,orderPath+"/hot-dish/ready",Owner,new{key=ready});
                await Expect(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,HttpStatusCode.Conflict,new{key=Guid.NewGuid()});
                var quoted=await Read(HttpMethod.Get,orderPath,buyer);
                JsonElement picked=default;
                foreach(var item in quoted.GetProperty("lines").EnumerateArray())
                    picked=await Read(HttpMethod.Post,orderPath+"/hot-dish/pickup",buyer,new{key=ready,lineKey=item.GetProperty("lineKey").GetGuid()});
                var accepted=await Read(HttpMethod.Get,orderPath,buyer);
                var acceptedLines=accepted.GetProperty("lines").EnumerateArray().ToArray();
                var lockedTerms=string.Join('\n',acceptedLines.Select(line=>line.GetProperty("currentTerms").GetString()));
                if(meal)
                {
                    StringAssert.Contains(lockedTerms,"主菜：卤鸡 150 克");
                    StringAssert.Contains(lockedTerms,"米饭：米饭 200 克");
                    StringAssert.Contains(lockedTerms,"配菜：青菜 80 克");
                    var side=acceptedLines.Single(line=>line.GetProperty("kind").GetString()=="RiceSide");
                    var proof=await Read(HttpMethod.Get,$"{orderPath}/lines/{side.GetProperty("lineKey").GetGuid()}/proof",buyer);
                    StringAssert.Contains(proof.GetProperty("evidence").GetString(),"替换配菜：蒜蓉西兰花");
                }
                var result=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
                Assert.AreEqual(total,result.GetProperty("recognizedAmount").GetDecimal());
                await VerifyGatewayRefundAsync(gateway,paid,orderKey,0);
                await Save(platform,new{category,draftKey,cover,orderKey,paymentKey=paid,total,original=draft.Title,lockedTerms,replacement=picked,settlement=result});
            }
            else if(cleaningUnit is not null)
                await VerifyMeasuredCleaningAsync(platform,orderKey,paid,orderPath);
            else
            {
                var quote=quotes[platform];
                var first=quote.Lines[0];
                var second=quote.Lines[1];
                clock.Set(first.StartsAt);
                var seller=$"{root}/api/occasion/orders/{orderKey}/lines/{first.LineKey}";
                var customer=$"{orderPath}/lines/{first.LineKey}";
                var handoff=Guid.NewGuid();
                await Read(HttpMethod.Post,seller+"/handoff",Owner,new{key=handoff,label=$"S19-{platform}-{orderKey:N}",note="双方核对厨房 A 油烟机外壳及滤网"});
                await Read(HttpMethod.Post,$"{customer}/handoff/{handoff}/confirm",buyer);
                var supplementQuote=Guid.NewGuid();
                var supplementOrder=Guid.NewGuid();
                await Read(HttpMethod.Post,seller+"/supplement",Owner,new{quoteKey=supplementQuote,amount=40,terms="厨房 A 油烟机油盒额外除垢"});
                var changeQuote=$"{commerce}/occasion-quotes/{supplementQuote}";
                var extra=new{requestId=supplementOrder,expectedTotal=40};
                var work=new{key=Guid.NewGuid(),note="清洗外壳和滤网，并完成额外油盒除垢"};
                await Expect(HttpMethod.Post,changeQuote+"/checkout",buyer,HttpStatusCode.Conflict,extra);
                await Expect(HttpMethod.Post,seller+"/work",Owner,HttpStatusCode.Conflict,work);
                await Read(HttpMethod.Post,changeQuote+"/approve",buyer,new{expectedTotal=40});
                var additional=await Read(HttpMethod.Post,changeQuote+"/checkout",buyer,extra);
                await Expect(HttpMethod.Post,seller+"/work",Owner,HttpStatusCode.Conflict,work);
                await pay(additional,supplementOrder);
                await Read(HttpMethod.Post,seller+"/work",Owner,work);
                var proofKey=Guid.NewGuid();
                await Read(HttpMethod.Post,customer+"/proof",Owner,new{proofKey,unitsDelivered=1,evidence="厨房 A 完成并试机，厨房 B 未做"});
                await Read(HttpMethod.Post,customer+"/accept",buyer,new{proofKey});
                if(afterSaleClockKey is not null)
                {
                    var supplementPaymentKey=await db.QuerySingleAsync<Guid>("""
                        SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                        WHERE o.ShopOrderKey=@supplementOrder AND p.Status='Applied'
                        """,new{supplementOrder});
                    var measured=new[]{
                        new{key=first.LineKey,ordered=1,completed=1,unit="台",accepted=true,share=160m,proofKey=(Guid?)proofKey},
                        new{key=second.LineKey,ordered=1,completed=0,unit="台",accepted=false,share=160m,proofKey=(Guid?)null}
                    };
                    await VerifyGatewayRefundAsync(gateway,paid,orderKey,0m);
                    await VerifyGatewayRefundAsync(gateway,supplementPaymentKey,supplementOrder,0m);
                    var output=Path.Combine(artifacts,platform,"after-sale");
                    await RunTimedFulfillmentScreensAsync(api,actors,"S19",platform,orderKey,output,new
                    {
                        afterSale=true,clockKey=afterSaleClockKey,due=quote.Due,afterDue=quote.Due.AddSeconds(1),
                        visits=measured,retained=new[]{first.LineKey},unit="台",amount=160m,total=360m,
                        buyerToken=platform=="web"?actors["customer"].Token:null,
                        reviewerToken=platform=="web"?null:actors["reviewer"].Token
                    });
                    var salePath=$"{commerce}/orders/{orderKey:D}/dispute/workspace";
                    var reviewPath=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
                    var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                    var final=(await Read(HttpMethod.Get,salePath,buyer)).Deserialize<OrderAfterSaleView>(options)!;
                    var reviewed=(await Read(HttpMethod.Get,reviewPath,Admin)).Deserialize<OrderAfterSaleView>(options)!;
                    Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
                    Assert.AreEqual(0m,final.Frozen);
                    Assert.AreEqual(360m,final.Paid);
                    Assert.AreEqual(40m,final.CleaningSupplementPaid);
                    Assert.AreEqual(160m,final.ApprovedRefund);
                    CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(e=>e.Party).ToArray());
                    CollectionAssert.AreEqual(new[]{first.LineKey},reviewed.Lines.Where(line=>line.MustRetain).Select(line=>line.Key).ToArray());
                    foreach(var line in reviewed.Lines)
                    {
                        var recorded=measured.Single(item=>item.key==line.Key);
                        Assert.AreEqual(recorded.share,line.Allocation);
                        Assert.AreEqual(recorded.proofKey,line.ProofKey);
                        Assert.AreEqual(new AfterSaleMeasurement(recorded.ordered,recorded.completed,recorded.unit),line.Measurement);
                    }
                    await Expect(HttpMethod.Get,salePath,other,HttpStatusCode.NotFound);
                    await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
                    var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                        platform=="web"?category:Path.Combine(platform,category),"after-sale-checks.json"),Ct));
                    Assert.AreEqual(160m,checks.GetProperty("expiredFreeze").GetDecimal());
                    Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
                    Assert.AreEqual(final.RefundKey,checks.GetProperty("refundKey").GetGuid());
                    var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                        SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                            coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                            r.RefundKey,r.Amount,r.FundTransactionId
                        FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                        """,new{orderKey});
                    Assert.AreEqual(paid,funds.PaymentKey);
                    Assert.AreEqual(320m,funds.Paid);
                    Assert.AreEqual(160m,funds.Earned);
                    Assert.AreEqual(160m,funds.Amount);
                    Assert.AreEqual(0m,funds.Residual);
                    Assert.AreEqual(final.RefundKey,funds.RefundKey);
                    var supplement=await db.QuerySingleAsync("""
                        SELECT o.ConfirmedPaidAmount AS "Paid",o.PrepaidAmount AS "Residual",
                            coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS "Earned",
                            (SELECT count(*) FROM dbo.ShopRefund WHERE ShopOrderId=o.Id) AS "RefundCount"
                        FROM dbo.ShopOrder o WHERE o.ShopOrderKey=@supplementOrder
                        """,new{supplementOrder});
                    Assert.AreEqual(40m,(decimal)supplement.Paid);
                    Assert.AreEqual(40m,(decimal)supplement.Earned);
                    Assert.AreEqual(0m,(decimal)supplement.Residual);
                    Assert.AreEqual(0L,(long)supplement.RefundCount);
                    await VerifyGatewayRefundAsync(gateway,paid,orderKey,160m);
                    await VerifyGatewayRefundAsync(gateway,supplementPaymentKey,supplementOrder,0m);
                    await Save(platform,new{category,cleaningUnit="台",draftKey,cover,orderKey,quote.Key,measured,
                        supplementOrder,supplementQuote,supplementPayment=supplementPaymentKey,supplement,handoff,
                        work=work.key,proofKey,final,review=reviewed,uiChecks=checks,funds,refundCount=1});
                    continue;
                }
                var disputePath=$"{commerce}/orders/{orderKey}/dispute";
                var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="厨房 B 未清洗"});
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                var frozen=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
                Assert.AreEqual(160m,frozen);
                await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="已验收 A，B 未做"});
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,new{requestId=Guid.NewGuid(),statement="确认 B 漏洗"});
                clock.Set(quote.Due.AddSeconds(1));
                var review=$"{root}/api/occasion-review/{orderKey}/resolve";
                var decision=new{retain=new[]{first.LineKey},reason="A 已验收，B 按成交明细退款"};
                var resolved=await Read(HttpMethod.Post,review,Admin,decision);
                var refundKey=resolved.GetProperty("refundKey").GetGuid();
                Assert.AreEqual(160m,resolved.GetProperty("approvedRefund").GetDecimal());
                await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
                Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,decision)).GetProperty("refundKey").GetGuid());
                await VerifyGatewayRefundAsync(gateway,paid,orderKey,160);
                var closed=await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{orderKey}/refund",Admin,new{refundKey});
                Assert.AreEqual("closed",closed.GetProperty("state").GetString());
                var supplementPayment=await db.QuerySingleAsync<Guid>("""
                    SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId WHERE o.ShopOrderKey=@supplementOrder
                    """,new{supplementOrder});
                await VerifyGatewayRefundAsync(gateway,supplementPayment,supplementOrder,0);
                await Save(platform,new{category,draftKey,cover,orderKey,paymentKey=paid,quote=quote.Key,First=first.LineKey,Second=second.LineKey,
                    supplementOrder,supplementQuote,supplementPayment,handoff,work=work.key,proofKey,disputeId=dispute.GetProperty("id").GetGuid(),
                    frozen,refundKey,disputeState=closed.GetProperty("state").GetString(),settlement=resolved});
            }
        }

        async Task VerifyMeasuredCleaningAsync(string platform,Guid orderKey,Guid payment,string orderPath)
        {
            var quote=quotes[platform];
            var confirmedQuote=await Read(HttpMethod.Get,$"{commerce}/occasion-quotes/{quote.Key:D}",buyer);
            Assert.AreEqual(JsonValueKind.String,confirmedQuote.GetProperty("approvedAt").ValueKind);
            var order=await Read(HttpMethod.Get,orderPath,buyer);
            Assert.AreEqual(quote.Key,order.GetProperty("quoteKey").GetGuid());
            var lines=order.GetProperty("lines").EnumerateArray().ToArray();
            CollectionAssert.AreEqual(quote.Lines.Select(line=>line.LineKey).ToArray(),
                lines.Select(line=>line.GetProperty("lineKey").GetGuid()).ToArray());
            for(var index=0;index<lines.Length;index++)
            {
                var line=lines[index];
                Assert.AreEqual(unitsPerLine,line.GetProperty("units").GetInt32());
                Assert.AreEqual(cleaning.Price,line.GetProperty("unitPrice").GetDecimal());
                Assert.Contains(expectedTerms[index],line.GetProperty("currentTerms").GetString()!);
            }
            var fulfilled=new List<object>();
            var retain=new List<Guid>();
            var proofs=new Dictionary<Guid,Guid>();
            for(var index=0;index<cleaning.Completed.Length;index++)
            {
                var line=quote.Lines[index];
                var completed=cleaning.Completed[index];
                var seller=SellerLine(line.LineKey);
                var client=$"{orderPath}/lines/{line.LineKey:D}";
                clock.Set(line.StartsAt.AddMinutes(4));
                var handoff=Guid.NewGuid();
                var work=new{key=Guid.NewGuid(),note=$"{line.Terms}已完成 {completed} {cleaningUnit}"};
                await Read(HttpMethod.Post,seller+"/handoff",Owner,new{key=handoff,label=$"S19-{platform}-{index+1}",note=$"核对{line.Terms}和清洗范围"});
                await Expect(HttpMethod.Post,seller+"/work",Owner,HttpStatusCode.Conflict,work);
                await Read(HttpMethod.Post,$"{client}/handoff/{handoff:D}/confirm",buyer);
                await Read(HttpMethod.Post,seller+"/work",Owner,work);
                clock.Set(line.EndsAt);
                var report=new{proofKey=Guid.NewGuid(),unitsDelivered=completed,evidence=work.note};
                await Expect(HttpMethod.Post,client+"/proof",Owner,HttpStatusCode.Conflict,report with{unitsDelivered=line.Units+1});
                await Read(HttpMethod.Post,client+"/proof",Owner,report);
                await Read(HttpMethod.Post,client+"/accept",buyer,new{report.proofKey});
                var accepted=await Read(HttpMethod.Get,client+"/proof",buyer);
                Assert.AreEqual(completed,accepted.GetProperty("unitsDelivered").GetInt32());
                retain.Add(line.LineKey);
                proofs.Add(line.LineKey,report.proofKey);
                fulfilled.Add(new{line.LineKey,handoff,work,report,accepted});
            }
            var amount=cleaningUnit=="平方米"?37m:90m;
            var earned=total-amount;
            Assert.AreEqual(amount,(cleaning.Units-cleaning.Completed.Sum())*cleaning.Price);
            if(afterSaleClockKey is not null)
            {
                Assert.IsTrue(clock.GetUtcNow()<quote.Due);
                var frozenBeforeDispute=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
                Assert.AreEqual(amount,frozenBeforeDispute);
                await VerifyGatewayRefundAsync(gateway,payment,orderKey,0m);
                var lockedAllocations=(await db.QueryAsync<(Guid Line,decimal Amount)>("""
                    SELECT i.ProductKey,i.NetPaidAllocation FROM dbo.ShopOrderItem i
                    JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey})).ToDictionary(row=>row.Line,row=>row.Amount);
                var measured=quote.Lines.Select((line,index)=>new
                {
                    key=line.LineKey,share=lockedAllocations[line.LineKey],accepted=retain.Contains(line.LineKey),ordered=line.Units,
                    completed=cleaning.Completed.ElementAtOrDefault(index),unit=cleaningUnit=="平方米"?"平方米":"个区域",
                    proofKey=proofs.TryGetValue(line.LineKey,out var proof)?(Guid?)proof:null
                }).ToArray();
                var output=Path.Combine(artifacts,platform,"after-sale");
                await RunTimedFulfillmentScreensAsync(api,actors,"S19",platform,orderKey,output,new
                {
                    afterSale=true,clockKey=afterSaleClockKey,due=quote.Due,afterDue=quote.Due.AddSeconds(1),visits=measured,retained=retain,
                    unit=cleaningUnit,amount,total,buyerToken=platform=="web"?actors["customer"].Token:null,
                    reviewerToken=platform=="web"?null:actors["reviewer"].Token
                });
                var salePath=$"{commerce}/orders/{orderKey:D}/dispute/workspace";
                var reviewPath=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
                var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                var closed=(await Read(HttpMethod.Get,salePath,buyer)).Deserialize<OrderAfterSaleView>(options)!;
                var reviewed=(await Read(HttpMethod.Get,reviewPath,Admin)).Deserialize<OrderAfterSaleView>(options)!;
                Assert.IsTrue(closed.Closed && closed.RefundedAt.HasValue);
                Assert.AreEqual(0m,closed.Frozen);
                Assert.AreEqual(total,closed.Paid);
                Assert.AreEqual(amount,closed.ApprovedRefund);
                CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},closed.Evidence.Select(e=>e.Party).ToArray());
                CollectionAssert.AreEqual(retain.ToArray(),reviewed.Lines.Where(line=>line.MustRetain).Select(line=>line.Key).ToArray());
                foreach(var line in reviewed.Lines)
                {
                    var recorded=measured.Single(item=>item.key==line.Key);
                    Assert.AreEqual(recorded.share,line.Allocation);
                    Assert.AreEqual(recorded.proofKey,line.ProofKey);
                    Assert.AreEqual(new AfterSaleMeasurement(recorded.ordered,recorded.completed,recorded.unit),line.Measurement);
                }
                await Expect(HttpMethod.Get,salePath,other,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
                var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                    platform=="web"?category:Path.Combine(platform,category),"after-sale-checks.json"),Ct));
                Assert.AreEqual(amount,checks.GetProperty("expiredFreeze").GetDecimal());
                Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
                Assert.AreEqual(closed.RefundKey,checks.GetProperty("refundKey").GetGuid());
                var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                    SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                        coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                        r.RefundKey,r.Amount,r.FundTransactionId
                    FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                    JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey});
                Assert.AreEqual(payment,funds.PaymentKey);
                Assert.AreEqual(total,funds.Paid);
                Assert.AreEqual(earned,funds.Earned);
                Assert.AreEqual(amount,funds.Amount);
                Assert.AreEqual(0m,funds.Residual);
                Assert.AreEqual(closed.RefundKey,funds.RefundKey);
                var refundCount=await db.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey});
                Assert.AreEqual(1,refundCount);
                await VerifyGatewayRefundAsync(gateway,payment,orderKey,amount);
                await Save(platform,new{category,cleaningUnit,draftKey,orderKey,quote.Key,confirmedQuote,total,measured,fulfilled,
                    final=closed,review=reviewed,uiChecks=checks,funds,refundCount});
                return;
            }
            var disputePath=$"{commerce}/orders/{orderKey:D}/dispute";
            var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="清洗仅完成部分成交明细，申请按未完成部分退款。"});
            clock.Set(quote.Due.AddSeconds(1));
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,SellerLine(quote.Lines[^1].LineKey)+"/work",Owner,HttpStatusCode.Conflict,
                new{key=Guid.NewGuid(),note="争议期间尝试补记服务"});
            var frozen=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
            Assert.AreEqual(amount,frozen);
            await VerifyGatewayRefundAsync(gateway,payment,orderKey,0m);
            var buyerEvidence=new{requestId=Guid.NewGuid(),statement="仅验收已完成的计量和清洗区域。"};
            var merchantEvidence=new{requestId=Guid.NewGuid(),statement="确认成交明细中仍有未清洗的部分。"};
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,buyerEvidence);
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey:D}/evidence",Owner,merchantEvidence);
            var review=$"{root}/api/occasion-review/{orderKey:D}/resolve";
            var decision=new{retain,reason="按成交单价和已验收数量结算，未完成部分按原付款退款。"};
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{retain=[..retain,Guid.NewGuid()]});
            var refund=await ReviewListingRefundAsync(orderKey,payment,review,decision,earned,amount);
            await Save(platform,new{category,cleaningUnit,draftKey,cover,orderKey,paymentKey=payment,total,quote.Key,
                listingTerms=quote.Terms,confirmedQuote,lines,fulfilled,frozen,dispute,buyerEvidence,merchantEvidence,decision,refund});

            string SellerLine(Guid lineKey)=>$"{root}/api/occasion/orders/{orderKey:D}/lines/{lineKey:D}";
        }

        async Task VerifyShortDumplingPickupAsync(string platform,Guid orderKey,Guid payment,string orderPath)
        {
            clock.Set(pickup);
            var order=await Read(HttpMethod.Get,orderPath,buyer);
            var items=order.GetProperty("lines").EnumerateArray().ToArray();
            var ordinary=items.Single(line=>line.GetProperty("kind").GetString()=="DumplingPieces");
            var tail=items.Single(line=>line.GetProperty("kind").GetString()=="DumplingTail");
            var ordinaryKey=ordinary.GetProperty("lineKey").GetGuid();
            var tailKey=tail.GetProperty("lineKey").GetGuid();
            Assert.AreEqual(11,ordinary.GetProperty("units").GetInt32());
            Assert.AreEqual(1,tail.GetProperty("units").GetInt32());
            Assert.AreEqual(1.66m,ordinary.GetProperty("unitPrice").GetDecimal());
            Assert.AreEqual(1.73m,tail.GetProperty("unitPrice").GetDecimal());
            var lockedAllocation=await db.QueryAsync<decimal>("""
                SELECT i.NetPaidAllocation FROM dbo.ShopOrderItem i JOIN dbo.OccasionOrderLine l ON l.OrderItemId=i.Id
                WHERE l.LineKey IN (@ordinaryKey,@tailKey) ORDER BY i.NetPaidAllocation DESC
                """,new{ordinaryKey,tailKey});
            CollectionAssert.AreEqual(new[]{18.26m,1.73m},lockedAllocation.ToArray());
            var handoff=Guid.NewGuid();
            var handoffPath=orderPath+"/hot-dish";
            await Expect(HttpMethod.Post,handoffPath+"/ready",Owner,HttpStatusCode.Conflict,new{key=handoff,pieces=13,serving="热食"});
            await Read(HttpMethod.Post,handoffPath+"/ready",Owner,new{key=handoff,pieces=9,serving="热食"});
            await Expect(HttpMethod.Post,handoffPath+"/pickup",buyer,HttpStatusCode.Conflict,new{key=handoff,pieces=12});
            await Expect(HttpMethod.Post,handoffPath+"/pickup",buyer,HttpStatusCode.Conflict,new{key=handoff,pieces=9,lineKey=tailKey});
            if(afterSaleClockKey is not null)
            {
                await VerifyDumplingAfterSaleAsync(platform,orderKey,payment,orderPath,handoff,ordinaryKey,tailKey,
                    order.GetProperty("dueAt").GetDateTimeOffset(),shortPickup:true);
                return;
            }
            var pickupRecord=await Read(HttpMethod.Post,handoffPath+"/pickup",buyer,new{key=handoff,pieces=9});
            Assert.AreEqual(9,pickupRecord.GetProperty("pickedUpQuantity").GetInt32());
            Assert.AreEqual(12,pickupRecord.GetProperty("orderedQuantity").GetInt32());
            var disputePath=$"{commerce}/orders/{orderKey}/dispute";
            var dispute=await Read(HttpMethod.Get,disputePath,buyer);
            var disputeId=dispute.GetProperty("id").GetGuid();
            await Expect(HttpMethod.Post,handoffPath+"/pickup",buyer,HttpStatusCode.Conflict,new{key=handoff,pieces=9});
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            var frozen=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
            Assert.AreEqual(5.05m,frozen);
            await VerifyGatewayRefundAsync(gateway,payment,orderKey,0);
            var buyerEvidence=new{requestId=Guid.NewGuid(),statement="柜台点数实取九个，缺三个。"};
            var merchantEvidence=new{requestId=Guid.NewGuid(),statement="交接记录登记热食九个。"};
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,buyerEvidence);
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,merchantEvidence);
            var review=$"{root}/api/occasion-review/{orderKey}/resolve";
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,new{retain=new[]{ordinaryKey,tailKey},reason="尝试将尾件记作已交付"});
            var decision=new{retain=new[]{ordinaryKey},reason="仅结算实取九个，缺三个按原逐件分摊及尾差原路退款。"};
            var refund=await ReviewListingRefundAsync(orderKey,payment,review,decision,14.94m,5.05m);
            var delivery=await Read(HttpMethod.Get,$"{orderPath}/lines/{ordinaryKey}/proof",buyer);
            Assert.AreEqual(9,delivery.GetProperty("unitsDelivered").GetInt32());
            await Save(platform,new{category,draftKey,cover,orderKey,paymentKey=payment,total,ordinary,tail,lockedAllocation,
                handoff,pickupRecord,delivery,disputeId,frozen,buyerEvidence,merchantEvidence,decision,refund});
        }

        async Task VerifyDumplingAfterSaleAsync(string platform,Guid orderKey,Guid payment,string orderPath,Guid handoff,Guid line,Guid tail,
            DateTimeOffset due,bool shortPickup)
        {
            var disputePath=$"{commerce}/orders/{orderKey:D}/dispute";
            await Expect(HttpMethod.Get,disputePath,buyer,HttpStatusCode.NotFound);
            await VerifyGatewayRefundAsync(gateway,payment,orderKey,0m);
            var output=Path.Combine(artifacts,platform,"after-sale");
            await RunTimedFulfillmentScreensAsync(api,actors,category,platform,orderKey,output,new
            {
                afterSale=true,clockKey=afterSaleClockKey,due,ready=handoff,line,tail,shortDumplings=shortPickup,
                buyerToken=platform=="web"?actors["customer"].Token:null,reviewerToken=actors["reviewer"].Token
            });
            Assert.IsTrue(clock.GetUtcNow()<due);
            var handoffRecord=await Read(HttpMethod.Get,orderPath+"/hot-dish",buyer);
            Assert.AreEqual("热食",handoffRecord.GetProperty("orderedServing").GetString());
            Assert.AreEqual(shortPickup?"热食":"冷食",handoffRecord.GetProperty("actualServing").GetString());
            Assert.AreEqual(12,handoffRecord.GetProperty("orderedQuantity").GetInt32());
            Assert.AreEqual(shortPickup?9:0,handoffRecord.GetProperty("pickedUpQuantity").GetInt32());
            Assert.AreEqual(shortPickup?JsonValueKind.Null:JsonValueKind.String,handoffRecord.GetProperty("refusedAt").ValueKind);
            JsonElement? delivery=shortPickup?await Read(HttpMethod.Get,$"{orderPath}/lines/{line:D}/proof",buyer):null;
            if(delivery is { } accepted) Assert.AreEqual(9,accepted.GetProperty("unitsDelivered").GetInt32());
            var refusalAudit=shortPickup?(long?)null:await db.QuerySingleAsync<long>("""
                SELECT Id FROM dbo.DocumentAudit WHERE EntityType='ShopOrder' AND EntityId=@orderKey AND Action='RefuseDumplingHandoff'
                """,new{orderKey});
            var reviewPath=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
            var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var final=(await Read(HttpMethod.Get,disputePath+"/workspace",buyer)).Deserialize<OrderAfterSaleView>(options)!;
            var reviewed=(await Read(HttpMethod.Get,reviewPath,Admin)).Deserialize<OrderAfterSaleView>(options)!;
            await Expect(HttpMethod.Get,disputePath+"/workspace",other,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
            var amount=shortPickup?5.05m:19.99m;
            Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
            Assert.AreEqual(19.99m,final.Paid);
            Assert.AreEqual(amount,final.ApprovedRefund);
            Assert.AreEqual(0m,final.Frozen);
            CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(item=>item.Party).ToArray());
            CollectionAssert.AreEqual(new[]{18.26m,1.73m},reviewed.Lines.Select(item=>item.Allocation).ToArray());
            CollectionAssert.AreEqual(shortPickup?new[]{line}:Array.Empty<Guid>(),reviewed.Lines.Where(item=>item.MustRetain).Select(item=>item.Key).ToArray());
            Assert.IsNull(reviewed.Lines.Single(item=>item.Key==tail).ProofKey);
            var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                platform=="web"?category:Path.Combine(platform,category),"after-sale-checks.json"),Ct));
            Assert.AreEqual(amount,checks.GetProperty("refusalFreeze").GetDecimal());
            Assert.AreEqual(409,checks.GetProperty("blockedPickupDuringDispute").GetInt32());
            Assert.AreEqual(409,checks.GetProperty("blockedSettlementDuringDispute").GetInt32());
            Assert.AreEqual(409,checks.GetProperty("blockedDecisionBeforeBothEvidence").GetInt32());
            if(shortPickup) Assert.AreEqual(409,checks.GetProperty("blockedUnearnedDecision").GetInt32());
            else Assert.AreEqual(final.CaseId,checks.GetProperty("repeatedRefusalCase").GetGuid());
            Assert.AreEqual(final.RefundKey,checks.GetProperty("refundKey").GetGuid());
            var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                    r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey});
            Assert.AreEqual(payment,funds.PaymentKey);
            Assert.AreEqual(19.99m-amount,funds.Earned);
            Assert.AreEqual(amount,funds.Amount);
            Assert.AreEqual(0m,funds.Residual);
            Assert.AreEqual(final.RefundKey,funds.RefundKey);
            await VerifyGatewayRefundAsync(gateway,payment,orderKey,amount);
            await Save(platform,new{category,draftKey,cover,orderKey,shortPickup,handoff,refusalAudit,handoffRecord,delivery,final,
                review=reviewed,uiChecks=checks,funds,refundCount=1});
        }

        async Task VerifyWrongFoodHandoffAsync(string platform,Guid orderKey,Guid payment,string orderPath)
        {
            clock.Set(pickup);
            var order=await Read(HttpMethod.Get,orderPath,buyer);
            var items=order.GetProperty("lines").EnumerateArray().ToArray();
            var line=dumpling?items.Single(item=>item.GetProperty("kind").GetString()=="DumplingPieces"):items.Single();
            var lineKey=line.GetProperty("lineKey").GetGuid();
            var lockedTerms=line.GetProperty("currentTerms").GetString()!;
            StringAssert.Contains(lockedTerms,dumpling?"出餐方式：热食":"汤底交付：汤面分装");
            if(dumpling) StringAssert.Contains(lockedTerms,"每份件数：12 个");
            var handoff=Guid.NewGuid();
            var handoffPath=orderPath+"/hot-dish";
            await Expect(HttpMethod.Post,handoffPath+"/ready",Owner,HttpStatusCode.Conflict,new{key=handoff});
            var attempted=await Read(HttpMethod.Post,handoffPath+"/ready",Owner,
                new{key=handoff,packaging=noodle?"汤面同装":null,pieces=dumpling?12:(int?)null,serving=dumpling?"冷食":null});
            Assert.AreEqual(dumpling?"热食":"汤面分装",attempted.GetProperty(dumpling?"orderedServing":"orderedPackaging").GetString());
            Assert.AreEqual(dumpling?"冷食":"汤面同装",attempted.GetProperty(dumpling?"actualServing":"actualPackaging").GetString());
            await Expect(HttpMethod.Post,handoffPath+"/pickup",buyer,HttpStatusCode.Conflict,
                new{key=handoff,lineKey=noodle?lineKey:(Guid?)null,pieces=dumpling?12:(int?)null});
            await Expect(HttpMethod.Post,handoffPath+"/refuse",other,HttpStatusCode.NotFound,new{key=handoff});
            await Expect(HttpMethod.Post,handoffPath+"/refuse",buyer,HttpStatusCode.Conflict,new{key=Guid.NewGuid()});
            if(afterSaleClockKey is not null && dumpling)
            {
                var tailKey=items.Single(item=>item.GetProperty("kind").GetString()=="DumplingTail").GetProperty("lineKey").GetGuid();
                await VerifyDumplingAfterSaleAsync(platform,orderKey,payment,orderPath,handoff,lineKey,tailKey,
                    order.GetProperty("dueAt").GetDateTimeOffset(),shortPickup:false);
                return;
            }
            if(afterSaleClockKey is not null)
            {
                await Expect(HttpMethod.Get,$"{commerce}/orders/{orderKey:D}/dispute",buyer,HttpStatusCode.NotFound);
                await VerifyGatewayRefundAsync(gateway,payment,orderKey,0m);
                var due=order.GetProperty("dueAt").GetDateTimeOffset();
                var output=Path.Combine(artifacts,platform,"after-sale");
                await RunTimedFulfillmentScreensAsync(api,actors,category,platform,orderKey,output,new
                {
                    afterSale=true,clockKey=afterSaleClockKey,due,ready=handoff,line=lineKey,
                    buyerToken=platform=="web"?actors["customer"].Token:null,
                    reviewerToken=actors["reviewer"].Token
                });
                Assert.IsTrue(clock.GetUtcNow()<due,"Recorded refusal should allow the review within the original pickup window.");
                var current=(await Read(HttpMethod.Get,handoffPath,buyer));
                Assert.AreEqual("汤面分装",current.GetProperty("orderedPackaging").GetString());
                Assert.AreEqual("汤面同装",current.GetProperty("actualPackaging").GetString());
                Assert.AreEqual(0,current.GetProperty("pickedUpQuantity").GetInt32());
                var refusedAt=current.GetProperty("refusedAt").GetDateTimeOffset();
                var refusalAudit=await db.QuerySingleAsync<long>("""
                    SELECT Id FROM dbo.DocumentAudit WHERE EntityType='ShopOrder' AND EntityId=@orderKey AND Action='RefuseNoodleHandoff'
                    """,new{orderKey});
                var salePath=$"{commerce}/orders/{orderKey:D}/dispute/workspace";
                var reviewPath=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
                var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                var final=(await Read(HttpMethod.Get,salePath,buyer)).Deserialize<OrderAfterSaleView>(options)!;
                var reviewed=(await Read(HttpMethod.Get,reviewPath,Admin)).Deserialize<OrderAfterSaleView>(options)!;
                Assert.AreEqual(new AfterSaleFoodHandoff("汤面分装","汤面同装",refusedAt,null),reviewed.FoodHandoff);
                Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
                Assert.AreEqual(total,final.Paid);
                Assert.AreEqual(total,final.ApprovedRefund);
                Assert.AreEqual(0m,final.Frozen);
                Assert.IsFalse(reviewed.Lines.Single().CanRetain);
                Assert.IsNull(reviewed.Lines.Single().ProofKey);
                CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(item=>item.Party).ToArray());
                await Expect(HttpMethod.Get,salePath,other,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
                var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                    platform=="web"?category:Path.Combine(platform,category),"after-sale-checks.json"),Ct));
                Assert.AreEqual(total,checks.GetProperty("refusalFreeze").GetDecimal());
                Assert.AreEqual(final.CaseId,checks.GetProperty("repeatedRefusalCase").GetGuid());
                Assert.AreEqual(409,checks.GetProperty("blockedPickupDuringDispute").GetInt32());
                Assert.AreEqual(409,checks.GetProperty("blockedSettlementDuringDispute").GetInt32());
                Assert.AreEqual(409,checks.GetProperty("blockedDecisionBeforeBothEvidence").GetInt32());
                Assert.AreEqual(final.RefundKey,checks.GetProperty("refundKey").GetGuid());
                var funds=await db.QuerySingleAsync<ServiceTestPayment>("""
                    SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                        coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                        r.RefundKey,r.Amount,r.FundTransactionId
                    FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                    JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey});
                Assert.AreEqual(payment,funds.PaymentKey);
                Assert.AreEqual(total,funds.Paid);
                Assert.AreEqual(0m,funds.Earned);
                Assert.AreEqual(total,funds.Amount);
                Assert.AreEqual(0m,funds.Residual);
                Assert.AreEqual(final.RefundKey,funds.RefundKey);
                var refundCount=await db.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey});
                Assert.AreEqual(1,refundCount);
                await VerifyGatewayRefundAsync(gateway,payment,orderKey,total);
                await Save(platform,new{category,draftKey,cover,orderKey,lockedTerms,attempted,refusedAt,refusalAudit,
                    refusalState=current,final,review=reviewed,uiChecks=checks,funds,refundCount});
                return;
            }
            var refusal=await Read(HttpMethod.Post,handoffPath+"/refuse",buyer,new{key=handoff});
            var disputeId=refusal.GetProperty("id").GetGuid();
            var repeatedRefusal=await Read(HttpMethod.Post,handoffPath+"/refuse",buyer,new{key=handoff});
            Assert.AreEqual(disputeId,repeatedRefusal.GetProperty("id").GetGuid());
            var state=await Read(HttpMethod.Get,handoffPath,buyer);
            Assert.IsTrue(state.GetProperty("refusedAt").GetDateTime()>DateTime.MinValue);
            Assert.AreEqual(0,state.GetProperty("pickedUpQuantity").GetInt32());
            await Expect(HttpMethod.Post,handoffPath+"/ready",Owner,HttpStatusCode.Conflict,
                new{key=Guid.NewGuid(),packaging=noodle?"汤面分装":null,pieces=dumpling?12:(int?)null,serving=dumpling?"热食":null});
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            var frozen=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
            Assert.AreEqual(total,frozen);
            await VerifyGatewayRefundAsync(gateway,payment,orderKey,0);
            var buyerEvidence=Guid.NewGuid();
            var merchantEvidence=Guid.NewGuid();
            await Read(HttpMethod.Post,$"{commerce}/orders/{orderKey}/dispute/evidence",buyer,
                new{requestId=buyerEvidence,statement=dumpling?"订单约定热食，柜台提供冷食，未收取。":"订单约定分装，柜台收到的是同装，未收取。"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,
                new{requestId=merchantEvidence,statement=dumpling?"现场实际登记冷食，客户拒收。":"现场登记同装，客户拒收。"});
            var review=$"{root}/api/occasion-review/{orderKey}/resolve";
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,new{retain=new[]{lineKey},reason="尝试按已收货结算"});
            var decision=new{retain=Array.Empty<Guid>(),reason="实际交付与成交约定不符，客户已拒收，按原付款全额退款。"};
            var refund=await ReviewListingRefundAsync(orderKey,payment,review,decision,0m,total);
            await Save(platform,new{category,draftKey,cover,orderKey,paymentKey=payment,total,lineKey,lockedTerms,handoff,
                attempted,refusal,repeatedRefusal,state,disputeId,buyerEvidence,merchantEvidence,frozen,decision,refund});
        }

        async Task<object> ReviewListingRefundAsync(Guid orderKey,Guid payment,string review,object decision,decimal earned,decimal amount)
        {
            await Expect(HttpMethod.Post,review,Owner,HttpStatusCode.Forbidden,decision);
            await Expect(HttpMethod.Post,review,buyer,HttpStatusCode.Forbidden,decision);
            var attempts=await Task.WhenAll(Read(HttpMethod.Post,review,Admin,decision),Read(HttpMethod.Post,review,Admin,decision));
            var refundKey=attempts[0].GetProperty("refundKey").GetGuid();
            foreach(var attempt in attempts)
            {
                Assert.AreEqual(refundKey,attempt.GetProperty("refundKey").GetGuid());
                Assert.AreEqual(earned,attempt.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(amount,attempt.GetProperty("approvedRefund").GetDecimal());
            }
            await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
            var settled=await Read(HttpMethod.Post,review,Admin,decision);
            Assert.AreEqual(refundKey,settled.GetProperty("refundKey").GetGuid());
            Assert.AreEqual(earned,settled.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(amount,settled.GetProperty("refundedAmount").GetDecimal());
            await VerifyGatewayRefundAsync(gateway,payment,orderKey,amount);
            var refunds=(await db.QueryAsync<decimal>("""
                SELECT r.Amount FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey})).ToArray();
            CollectionAssert.AreEqual(new[]{amount},refunds);
            var confirmation=$"{root}/api/order-dispute-review/{orderKey}/refund";
            var confirmations=new[]{await Read(HttpMethod.Post,confirmation,Admin,new{refundKey}),
                await Read(HttpMethod.Post,confirmation,Admin,new{refundKey})};
            foreach(var result in confirmations)
            {
                Assert.AreEqual("closed",result.GetProperty("state").GetString());
                Assert.AreEqual(refundKey,result.GetProperty("refundKey").GetGuid());
            }
            return new{reviewer=Admin,refundKey,refundCount=refunds.Length,channelRefundBeforeReview=0m,
                refundedByOriginalPayment=refunds.Single(),reviewAttempts=attempts.Append(settled),confirmations};
        }

        Guid? Quote(string platform)=>quotes.TryGetValue(platform,out var quote)?quote.Key:null;
        SampleTestLine Visit(string terms,DateTimeOffset at)=>
            new(Guid.NewGuid(),"CleaningTask",terms,Owner,at,at.AddMinutes(20),unitsPerLine,cleaning.Price);
        Task Save(string platform,object receipt)=>File.WriteAllTextAsync(Path.Combine(artifacts,$"{platform}-processing.json"),
            JsonSerializer.Serialize(receipt,new JsonSerializerOptions{WriteIndented=true}),Ct);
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
