using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod] public Task SpecialtyCleaningS19LocksPerUnitPricingAndRefundsUnperformedWork()=>VerifyTradeAsync("S19",0);
    [TestMethod] public Task SpecialtyCleaningS19RefundsMissingSquareMeters()=>VerifyTradeAsync("S19",0,cleaningUnit:"平方米");
    [TestMethod] public Task SpecialtyCleaningS19RefundsTheMissingArea()=>VerifyTradeAsync("S19",0,cleaningUnit:"区域");
    [TestMethod] public Task LaundryS29KeepsItemHandoffsAndRefundsTheMissingItem()=>VerifyTradeAsync("S29",0);
    [TestMethod] public Task LaundryS29RefundsPaidSupplementForTheMissingItem()=>VerifyTradeAsync("S29",0,sampleRefundSupplement:true);
    [TestMethod] public Task LaundryS29ShortReturnAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("S29",0,fulfillmentUi:true,afterSaleScreens:true);
    [TestMethod] public Task LaundryS29SplitRefundAfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("S29",0,fulfillmentUi:true,afterSaleScreens:true,sampleRefundSupplement:true);
    [TestMethod] public Task DesignS30RefundsUndeliveredSourceFiles()=>VerifyTradeAsync("S30",0);
    [TestMethod] public Task CateringS31RefundsOnlyMissingPortions()=>VerifyTradeAsync("S31",0);
    [TestMethod] public Task PetS32ReservesItsSlotAndRefundsUnperformedCare()=>VerifyTradeAsync("S32",0);

    [TestMethod] public Task DesignS30AfterSaleOnThreePlatforms()=>VerifyTradeAsync("S30",0,fulfillmentUi:true,afterSaleScreens:true);
    [TestMethod] public Task CateringS31AfterSaleOnThreePlatforms()=>VerifyTradeAsync("S31",0,fulfillmentUi:true,afterSaleScreens:true);
    [TestMethod] public Task PetS32AfterSaleOnThreePlatforms()=>VerifyTradeAsync("S32",0,fulfillmentUi:true,afterSaleScreens:true);

    private async Task VerifySampleServiceAsync(string category,HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool sampleRefundSupplement,string? cleaningUnit,string? afterSaleClockKey)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        var draftKey=Guid.NewGuid();
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code==category);
        var laundryBrowser=category=="S29" && afterSaleClockKey is null && !sampleRefundSupplement &&
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL"));
        if(laundryBrowser)
        {
            artifacts=await RunCommerceBrowserAsync(api,actors,"listing-three-views-live.cjs",new()
            {
                ["LISTING_FIXTURE_TEMPLATES"]=JsonSerializer.Serialize(new[]{new{code=category,example=template.Example}})
            },listingWorkspace:true);
            var receiptFile=Path.Combine(artifacts,"web-receipts.json");
            var receipt=JsonNode.Parse(await File.ReadAllTextAsync(receiptFile,Ct))!.AsArray();
            draftKey=Guid.Parse(receipt[0]!["draftKey"]!.GetValue<string>());
            if(Environment.GetEnvironmentVariable("ESHOP_TEST_LISTING_NATIVE")=="1")
            {
                receipt[0]!["templateVersion"]=template.Version;
                await File.WriteAllTextAsync(receiptFile,receipt.ToJsonString(),Ct);
                await RunSampleNativeAsync(api,actors["merchant"].Token);
            }
        }
        else
        {
            var fields=template.Fields.ToDictionary(f=>f.Key,f=>f.Options is {Length:>0}?f.Options[0]:f.Kind switch
            {
                "integer"=>f.Key switch{"quantity"=>category=="S31"?"30":"2","minimum"=>"20",_=>"2"},
                "money"=>f.Key switch{"fee"=>category=="S30"?"200":"68","unit_fee"=>category switch{"S19"=>"160","S29"=>"28.50",_=>"24"},_=>"0"},
                _=>$"隔离协议：{f.Label}"
            });
            if(category=="S19")
            {
                fields["billing"]=cleaningUnit??"台";
                (fields["quantity"],fields["unit_fee"],fields["scope"],fields["acceptance"])=cleaningUnit switch
                {
                    "平方米"=>("8","18.50","厨房地砖 8 平方米","按完成面积核对去油污结果"),
                    "区域"=>("3","90","厨房、储物间、走廊三个区域","逐区域验收"),
                    _=>("2","160","两台油烟机\n清洗外壳和滤网","逐台记录滤网及外壳的清洁结果")
                };
            }
            var saved=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey:D}",Owner,
                new SaveListingEditDraft(category,template.Version,template.Example,fields,0));
            Assert.AreEqual(0,saved.GetProperty("missingFields").GetArrayLength());
        }
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings[$"LocalCommerce:SampleServiceDrafts:{category}"]=draftKey.ToString("D");
        settings["LocalCommerce:SampleServicePetSlot"]=clock.GetUtcNow().AddHours(1).ToString("O");
        if(afterSaleClockKey is null) await WalkOrderAsync(null,null);
        else if(category=="S29")
        {
            var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var galleryPath=$"{listing}/galleries/draft/{draftKey:D}";
            var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(options)!;
            var chosen=gallery.Samples.Single().ImageKey;
            if(!gallery.Images.Any(image=>image.ImageKey==chosen))
                gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{chosen}?revision={gallery.Revision}",Owner))
                    .Deserialize<ListingGallery>(options)!;
            await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,
                gallery.Images.Select(image=>image.ImageKey).ToArray(),chosen));
            var draft=(await Read(HttpMethod.Get,$"{listing}/drafts/{draftKey:D}",Owner)).Deserialize<ListingEditDraft>(options)!;
            using var imageResponse=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{chosen}",Owner);
            imageResponse.EnsureSuccessStatusCode();
            var cover=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await imageResponse.Content.ReadAsByteArrayAsync(Ct)));
            var initialTime=clock.GetUtcNow();
            await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
            {
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code=category,draftKey,draft.Revision,total=57m,cover,quantity=2},options)
            },listingWorkspace:true);
            await File.WriteAllTextAsync(Path.Combine(artifacts!,"web-receipts.json"),JsonSerializer.Serialize(new[]{
                new{code=category,draftKey,draft.TemplateVersion,second=chosen,quantity=2,trial=new{windows=(Guid?)null,android=(Guid?)null}}
            },options),Ct);
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
            var orderKeys=new HashSet<Guid>();
            foreach(var platform in new[]{"web","windows","android"})
            {
                var receiptPath=platform=="web"?Path.Combine(artifacts!,platform,"order.json"):
                    Path.Combine(artifacts!,platform,category,"order.json");
                using var receipt=JsonDocument.Parse(await File.ReadAllTextAsync(receiptPath,Ct));
                var key=receipt.RootElement.GetProperty("orderKey").GetGuid();
                Assert.IsTrue(orderKeys.Add(key));
                Assert.AreEqual(57m,receipt.RootElement.GetProperty("total").GetDecimal());
                Assert.AreEqual(draftKey,receipt.RootElement.GetProperty("draftKey").GetGuid());
                clock.Set(initialTime);
                await WalkOrderAsync(platform,key);
            }
        }

        else
        {
            var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var galleryPath=$"{listing}/galleries/draft/{draftKey:D}";
            var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(options)!;
            var image=gallery.Samples.Single().ImageKey;
            gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{image}?revision={gallery.Revision}",Owner))
                .Deserialize<ListingGallery>(options)!;
            await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,
                gallery.Images.Select(item=>item.ImageKey).ToArray(),image));
            var draft=(await Read(HttpMethod.Get,$"{listing}/drafts/{draftKey:D}",Owner)).Deserialize<ListingEditDraft>(options)!;
            using var response=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{image}",Owner);
            response.EnsureSuccessStatusCode();
            var cover=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await response.Content.ReadAsByteArrayAsync(Ct)));
            var firstTime=clock.GetUtcNow();
            foreach(var platform in new[]{"web","windows","android"})
            {
                settings["LocalCommerce:SampleServicePetSlot"]=clock.GetUtcNow().AddHours(1).ToString("O");
                await WalkClientOrderAsync(platform);
                clock.Set(firstTime.AddDays(platform=="web"?1:2));
            }

            async Task<Guid> CheckoutOnClientAsync(string platform,Guid? quote,decimal total)
            {
                var trialPath=$"/api/hosted-shops/1/commerce/listing-trials/{category}/{draftKey:D}";
                var offer=await Read(HttpMethod.Get,trialPath+(quote is {} key?$"?quoteKey={key:D}":""),actors["customer"].Person);
                Assert.AreEqual(total,offer.GetProperty("total").GetDecimal());
                if(platform=="web")
                {
                    var expectedTerms=category switch
                    {
                        "S30"=>new[]{"菜单初稿 v1","可编辑源文件与商用授权","¥80.00","¥120.00"},
                        "S31"=>new[]{"第一批 16 份","第二批 14 份","¥24.00"},
                        _=>new[]{"交接原状","交还验收","拒绝的加项不得实施或收费"}
                    };
                    await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
                    {
                        ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code=category,draftKey,draft.Revision,total,cover,quote,expectedTerms},options)
                    },listingWorkspace:true);
                }
                else
                {
                    await File.WriteAllTextAsync(Path.Combine(artifacts!,"web-receipts.json"),JsonSerializer.Serialize(new[]{
                        new{code=category,draftKey,draft.TemplateVersion,second=image,trial=new{windows=quote,android=quote}}
                    },options),Ct);
                    await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,platform);
                }
                var receipt=platform=="web"?Path.Combine(artifacts!,platform,"order.json"):
                    Path.Combine(artifacts!,platform,category,"order.json");
                using var order=JsonDocument.Parse(await File.ReadAllTextAsync(receipt,Ct));
                Assert.AreEqual(total,order.RootElement.GetProperty("total").GetDecimal());
                Assert.AreEqual(draftKey,order.RootElement.GetProperty("draftKey").GetGuid());
                return order.RootElement.GetProperty("orderKey").GetGuid();
            }

            Task WalkClientOrderAsync(string platform)=>VerifySampleOrderAsync(category,api,db,gateway,actors,
                settings,clock,pay,wait,sampleRefundSupplement,cleaningUnit,afterSaleClockKey,draftKey,template.Example,
                artifacts,laundryBrowser,platform,null,(quote,total)=>CheckoutOnClientAsync(platform,quote,total));
        }

        Task WalkOrderAsync(string? platform,Guid? fromClient)=>VerifySampleOrderAsync(category,api,db,gateway,actors,
            settings,clock,pay,wait,sampleRefundSupplement,cleaningUnit,afterSaleClockKey,draftKey,template.Example,
            artifacts,laundryBrowser,platform,fromClient);

        Task<JsonElement> Read(HttpMethod method,string url,Guid person,object? data=null) =>
            ReadSampleResponseAsync(api,method,url,person,data);
    }

    private async Task VerifySampleOrderAsync(string category,HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool sampleRefundSupplement,string? cleaningUnit,
        string? afterSaleClockKey,Guid draftKey,string title,string? artifacts,bool laundryBrowser,string? platform,Guid? fromClient,Func<Guid?,decimal,Task<Guid>>? checkoutOnClient=null)
    {
        const string root="/api/hosted-shops/1";
        var buyer=actors["customer"].Person;
        var other=actors["other"].Person;
        var direct=$"{root}/commerce/sample-services/{category}/{draftKey:D}";
        var start=clock.GetUtcNow().AddHours(1);
        var due=start.AddHours(3);
        var orderKey=fromClient??Guid.NewGuid();
        decimal total;
        JsonElement checkout;
        Guid? quoteKey=null;
        var requestLocation=category=="S29"?"城北洗护店柜台":category=="S32"?"小型犬预约洗护店":"隔离门店收货点";
        if(category is "S29" or "S32")
        {
            var offer=await Read(HttpMethod.Get,direct,buyer);
            var perUnit=offer.GetProperty("price").GetDecimal();
            Assert.AreEqual(category=="S29"?28.50m:68m,perUnit);
            var units=category=="S29"?2:1;
            total=perUnit*units;
            DateTimeOffset? expectedSlot=category=="S32"?offer.GetProperty("slot").GetDateTimeOffset():null;
            var request=new{requestId=orderKey,expectedTotal=total,expectedRevision=offer.GetProperty("revision").GetInt64(),
                units,location=requestLocation,expectedSlot};
            await Expect(HttpMethod.Post,direct+"/checkout",buyer,HttpStatusCode.Conflict,request with{expectedTotal=total-1});
            await Expect(HttpMethod.Post,direct+"/checkout",buyer,HttpStatusCode.Conflict,request with{expectedRevision=0});
            if(expectedSlot is {} currentSlot)
                await Expect(HttpMethod.Post,direct+"/checkout",buyer,HttpStatusCode.Conflict,request with{expectedSlot=(DateTimeOffset?)currentSlot.AddHours(1)});
            if(laundryBrowser)
            {
                var checkoutArtifacts=await RunCommerceBrowserAsync(api,actors,"piece-laundry-checkout-live.cjs",new()
                {
                    ["LAUNDRY_DRAFT"]=draftKey.ToString("D")
                },listingWorkspace:true);
                using var browserOrder=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(checkoutArtifacts,"laundry-web-order.json"),Ct));
                orderKey=browserOrder.RootElement.GetProperty("orderKey").GetGuid();
                request=request with{requestId=orderKey};
            }
            if(checkoutOnClient is not null) orderKey=await checkoutOnClient(null,total);
            if(fromClient.HasValue || checkoutOnClient is not null)
                checkout=await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer);
            else
            {
                checkout=await Read(HttpMethod.Post,direct+"/checkout",buyer,request);
                var replay=await Read(HttpMethod.Post,direct+"/checkout",buyer,request);
                Assert.AreEqual(orderKey,replay.GetProperty("requestId").GetGuid());
            }
            if(category=="S32") await Expect(HttpMethod.Post,direct+"/checkout",other,HttpStatusCode.Conflict,request with{requestId=Guid.NewGuid()});
            if(category=="S29") { start=clock.GetUtcNow().AddMinutes(30); due=start.AddDays(2); }
            else due=start.AddHours(1);
        }
        else
        {
            quoteKey=Guid.NewGuid();
            var lines=category switch
            {
                "S19" when cleaningUnit=="平方米"=>new[]{QuoteLine("CleaningTask","厨房地砖",8,18.50m,start)},
                "S19" when cleaningUnit=="区域"=>new[]{QuoteLine("CleaningTask","厨房",1,90,start),
                    QuoteLine("CleaningTask","储物间",1,90,start.AddMinutes(25)),QuoteLine("CleaningTask","走廊",1,90,start.AddMinutes(50))},
                "S19"=>new[]{QuoteLine("CleaningTask","厨房 A 油烟机",1,160,start),
                    QuoteLine("CleaningTask","厨房 B 油烟机",1,160,start.AddMinutes(25))},
                "S30"=>new[]{QuoteLine("Design","菜单初稿 v1，检查尺寸和版数",1,80,start),
                    QuoteLine("Design","可编辑源文件与商用授权，最终交付",1,120,start.AddMinutes(5))},
                _=>new[]{QuoteLine("MealBatch","第一批 16 份鸡腿饭，午间签收",16,24,start),
                    QuoteLine("MealBatch","第二批 14 份鸡腿饭，分批签收",14,24,start.AddMinutes(5))}
            };
            total=lines.Sum(l=>l.Units*l.UnitPrice);
            var quoteInput=new{quoteKey,category,buyer,title,location=requestLocation,dueAt=due,lines,draftKey};
            var quotePath=$"{root}/api/occasion/quotes";
            if(category=="S19")
            {
                await Expect(HttpMethod.Post,quotePath,Owner,HttpStatusCode.NotFound,quoteInput with{draftKey=Guid.NewGuid()});
                if(cleaningUnit!="平方米")
                    await Expect(HttpMethod.Post,quotePath,Owner,HttpStatusCode.Conflict,
                        quoteInput with{lines=new[]{lines[0] with{Units=lines.Length}}});
                await Expect(HttpMethod.Post,quotePath,Owner,HttpStatusCode.Conflict,
                    quoteInput with{lines=lines.Select((line,index)=>index==0?line with{UnitPrice=line.UnitPrice+1}:line).ToArray()});
            }
            var quoted=await Read(HttpMethod.Post,quotePath,Owner,quoteInput);
            Assert.AreEqual(total,quoted.GetProperty("total").GetDecimal());
            if(category=="S19")
            {
                var terms=quoted.GetProperty("lines")[0].GetProperty("terms").GetString() ?? "";
                Assert.Contains(cleaningUnit??"台",terms);
                if(cleaningUnit is null)
                {
                    Assert.Contains("两台油烟机\n清洗外壳和滤网",terms);
                    Assert.Contains("逐台记录滤网及外壳的清洁结果",terms);
                }
            }
            var request=new{requestId=orderKey,expectedTotal=total};
            await Expect(HttpMethod.Post,Quote(quoteKey.Value)+"/checkout",buyer,HttpStatusCode.Conflict,request);
            await Expect(HttpMethod.Post,Quote(quoteKey.Value)+"/approve",other,HttpStatusCode.NotFound,new{expectedTotal=total});
            if(checkoutOnClient is not null)
            {
                orderKey=await checkoutOnClient(quoteKey,total);
                checkout=await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer);
            }
            else
            {
                await Read(HttpMethod.Post,Quote(quoteKey.Value)+"/approve",buyer,new{expectedTotal=total});
                checkout=await Read(HttpMethod.Post,Quote(quoteKey.Value)+"/checkout",buyer,request);
            }
        }
        Assert.AreEqual(total,checkout.GetProperty("total").GetDecimal());
        var orderView=await Read(HttpMethod.Get,Order(orderKey),buyer);
        if(platform is not null) due=orderView.GetProperty("dueAt").GetDateTimeOffset();
        var linesView=orderView.GetProperty("lines");
        var keys=linesView.EnumerateArray().Select(line=>line.GetProperty("lineKey").GetGuid()).ToArray();
        var early=new{key=Guid.NewGuid(),label=$"{category}-EARLY",note="未付款前尝试登记交接"};
        await Expect(HttpMethod.Post,Seller(keys[0])+"/handoff",Owner,HttpStatusCode.Conflict,early);
        await pay(checkout,orderKey);
        if(category=="S32") await Expect(HttpMethod.Post,Seller(keys[0])+"/handoff",Owner,HttpStatusCode.Conflict,early);
        clock.Set(start.AddMinutes(4));

        var handoffs=new List<object>();
        var laundryIntake=new Dictionary<Guid,JsonElement>();
        var retained=new List<Guid>();
        Guid? supplementOrder=null;
        Guid? supplementQuote=null;
        var supplementPrice=category switch{"S19"=>40m,"S29"=>6.50m,_=>12m};
        var firstNote=category switch
        {
            "S19" when cleaningUnit=="平方米"=>"客户与商家核对清洗面积为 8 平方米",
            "S19" when cleaningUnit=="区域"=>"客户与商家确认厨房区域清洗范围",
            "S19"=>"客户核对厨房 A 油烟机、现状和外壳滤网清洗范围",
            "S29"=>"白棉衬衫，右袖有旧墨点，衣领已有轻微磨痕",
            "S30"=>"客户授权的原稿及字号、版面规格已接收",
            "S31"=>"与客户核对菜单、过敏原、配送时段及第一批餐数",
            _=>"小型犬精神正常，交接时登记轻微打结，客户联系方式已确认"
        };
        var first=await Handoff(keys[0],1,firstNote);
        if(keys.Length>1)
        {
            var secondNote=category switch{"S19" when cleaningUnit=="区域"=>"客户确认储物间清洗范围","S19"=>"客户确认厨房 B 油烟机的入场记录","S29"=>"蓝衬衫，左侧下摆旧划痕，按原件挂牌","S30"=>"交付清单含源文件和商用使用范围",
                _=>"第二批餐点拟送 14 份，分批核对"};
            await Expect(HttpMethod.Post,Seller(keys[1])+"/handoff",Owner,HttpStatusCode.Conflict,new
            {
                key=Guid.NewGuid(),label=$"{category}-{orderKey:N}-01",note=secondNote
            });
            await Handoff(keys[1],2,secondNote);
        }
        if(category=="S19" && cleaningUnit is null || category is "S29" or "S32")
        {
            var added=Guid.NewGuid();
            supplementQuote=added;
            var surchargeLine=sampleRefundSupplement?keys[1]:keys[0];
            var amount=supplementPrice;
            await Read(HttpMethod.Post,Seller(surchargeLine)+"/supplement",Owner,new{quoteKey=added,amount,
                terms=category switch{"S19"=>"厨房 A 油烟机油盒专项除垢","S29"=>"顽渍专项处理，另付 6.50 元",_=>"除结附加项目"}});
            var addRequest=new{requestId=Guid.NewGuid(),expectedTotal=amount};
            await Expect(HttpMethod.Post,Seller(surchargeLine)+"/work",Owner,HttpStatusCode.Conflict,new{key=Guid.NewGuid(),note="未确认加价"});
            await Expect(HttpMethod.Post,Quote(added)+"/checkout",buyer,HttpStatusCode.Conflict,addRequest);
            if(category is "S19" or "S29")
            {
                await Expect(HttpMethod.Post,Quote(added)+"/approve",other,HttpStatusCode.NotFound,new{expectedTotal=amount});
                await Expect(HttpMethod.Post,Quote(added)+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=amount+1});
                await Read(HttpMethod.Post,Quote(added)+"/approve",buyer,new{expectedTotal=amount});
                var extra=await Read(HttpMethod.Post,Quote(added)+"/checkout",buyer,addRequest);
                await Expect(HttpMethod.Post,Seller(surchargeLine)+"/work",Owner,HttpStatusCode.Conflict,new{key=Guid.NewGuid(),note="已确认但未付款"});
                await pay(extra,addRequest.requestId);
                supplementOrder=addRequest.requestId;
            }
            else
            {
                await Read(HttpMethod.Post,Quote(added)+"/decline",buyer);
                await Expect(HttpMethod.Post,Quote(added)+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=amount});
            }
        }
        clock.Set(start.AddMinutes(20));
        if(category!="S32")
        {
            var deliveredUnits=category switch{"S19" when cleaningUnit=="平方米"=>6,"S31"=>16,_=>1};
            await Deliver(keys[0],deliveredUnits,category switch
            {
                "S19" when cleaningUnit=="平方米"=>"清洗并验收 6 平方米，另外 2 平方米未做",
                "S19" when cleaningUnit=="区域"=>"客户验收厨房区域",
                "S19"=>"厨房 A 外壳与滤网完成清洗，已另付的油盒除垢一并验收",
                "S29"=>sampleRefundSupplement?"按本件吊牌完成干洗并交还白衬衫":"按本件吊牌完成干洗、去渍，交还白衬衫",
                "S30"=>"按版面要求交付菜单初稿 v1，确认一轮校样",
                _=>"首批 16 份签收，按原菜单交货"
            });
            if(category=="S31") await Deliver(keys[1],12,"第二批实际签收 12 份，两份未送达");
            if(category=="S19" && cleaningUnit=="区域")
            {
                clock.Set(start.AddMinutes(45));
                await Deliver(keys[1],1,"客户验收储物间，走廊未做");
            }
            if(category=="S29")
            {
                var missedWork=Guid.NewGuid();
                await Read(HttpMethod.Post,Seller(keys[1])+"/work",Owner,new{key=missedWork,note="蓝衬衫已干洗，交还时未找到原件"});
                handoffs.Add(new{line=keys[1],work=missedWork});
            }
        }
        var expected=category switch{"S19" when cleaningUnit=="平方米"=>37m,"S19" when cleaningUnit=="区域"=>90m,
            "S19"=>160m,"S29"=>28.50m,"S30"=>120m,"S31"=>48m,_=>68m};
        var disputePath=$"{root}/commerce/orders/{orderKey:D}/dispute";
        var reviewPath=$"{root}/api/occasion-review/{orderKey:D}";
        var reviewHandoff=$"{reviewPath}/lines/{keys[0]:D}/handoff";
        await Expect(HttpMethod.Get,reviewHandoff,Admin,HttpStatusCode.NotFound);
        if(checkoutOnClient is not null)
        {
            var before=await PaymentAsync(orderKey);
            Assert.AreEqual(expected,before.Residual);
            await VerifyGatewayRefundAsync(gateway,before.PaymentKey,orderKey,0m);
            var visits=linesView.EnumerateArray().Select(line=>new
            {
                key=line.GetProperty("lineKey").GetGuid(),
                share=line.GetProperty("unitPrice").GetDecimal()*line.GetProperty("units").GetInt32(),
                accepted=retained.Contains(line.GetProperty("lineKey").GetGuid())
            }).ToArray();
            var output=Path.Combine(artifacts!,platform!,"after-sale");
            await RunTimedFulfillmentScreensAsync(api,actors,category,platform!,orderKey,output,new
            {
                afterSale=true,clockKey=afterSaleClockKey,due,afterDue=due.AddSeconds(1),visits,retained,
                amount=expected,total,line=keys[0],buyerToken=platform=="web"?actors["customer"].Token:null,reviewerToken=actors["reviewer"].Token
            });
            var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var final=(await Read(HttpMethod.Get,disputePath+"/workspace",buyer)).Deserialize<OrderAfterSaleView>(options)!;
            await Expect(HttpMethod.Get,disputePath+"/workspace",other,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Get,reviewPath.Replace("occasion-review","order-dispute-review")+"/workspace",Owner,HttpStatusCode.Forbidden);
            Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
            Assert.AreEqual(0m,final.Frozen);
            Assert.AreEqual(total,final.Paid);
            Assert.AreEqual(expected,final.ApprovedRefund);
            CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(e=>e.Party).ToArray());
            var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                platform=="web"?category:Path.Combine(platform!,category),"after-sale-checks.json"),Ct));
            Assert.AreEqual(expected,checks.GetProperty("expiredFreeze").GetDecimal());
            Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
            var settled=await PaymentAsync(orderKey);
            Assert.AreEqual(total,settled.Paid);
            Assert.AreEqual(total-expected,settled.Earned);
            Assert.AreEqual(expected,settled.Amount);
            Assert.AreEqual(0m,settled.Residual);
            Assert.AreEqual(settled.RefundKey,checks.GetProperty("refundKey").GetGuid());
            Assert.AreEqual(settled.RefundKey,final.RefundReceipts!.Single().RefundKey);
            await VerifyGatewayRefundAsync(gateway,settled.PaymentKey,orderKey,expected);
            var completedVisit=category=="S32"?await CompletePetVisitAsync():null;
            await File.WriteAllTextAsync(Path.Combine(artifacts!,$"{platform}-processing.json"),JsonSerializer.Serialize(new
            {
                category,draftKey,quoteKey,orderKey,visits,retained,handOffs=handoffs,
                funds=settled,final,uiChecks=checks,completedVisit,supplementQuote
            },new JsonSerializerOptions{WriteIndented=true}),Ct);
            return;
        }
        if(platform is not null)
        {
            var supplementKey=supplementOrder!.Value;
            var heldBefore=await PaymentAsync(orderKey);
            var extraBefore=await PaymentAsync(supplementKey);
            var extraFrozen=sampleRefundSupplement?6.50m:0m;
            Assert.AreEqual(expected,heldBefore.Residual);
            Assert.AreEqual(extraFrozen,extraBefore.Residual);
            await VerifyGatewayRefundAsync(gateway,heldBefore.PaymentKey,orderKey,0m);
            await VerifyGatewayRefundAsync(gateway,extraBefore.PaymentKey,supplementKey,0m);
            var output=Path.Combine(artifacts!,platform,"after-sale");
            var visits=keys.Select(key=>new{key,share=28.50m,accepted=retained.Contains(key),
                handoff=laundryIntake[key].GetProperty("handoffKey").GetGuid(),
                label=laundryIntake[key].GetProperty("label").GetString(),
                condition=laundryIntake[key].GetProperty("conditionNote").GetString()}).ToArray();
            await RunTimedFulfillmentScreensAsync(api,actors,category,platform,orderKey,output,new
            {
                afterSale=true,clockKey=afterSaleClockKey,due,afterDue=due.AddSeconds(1),visits,retained,
                amount=expected+extraFrozen,extraFrozen,total=total+supplementPrice,line=keys[0],
                buyerToken=platform=="web"?actors["customer"].Token:null,reviewerToken=actors["reviewer"].Token
            });
            var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var final=(await Read(HttpMethod.Get,disputePath+"/workspace",buyer)).Deserialize<OrderAfterSaleView>(json)!;
            var reviewed=(await Read(HttpMethod.Get,reviewPath.Replace("occasion-review","order-dispute-review")+"/workspace",Admin))
                .Deserialize<OrderAfterSaleView>(json)!;
            await Expect(HttpMethod.Get,disputePath+"/workspace",other,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Get,reviewPath.Replace("occasion-review","order-dispute-review")+"/workspace",Owner,HttpStatusCode.Forbidden);
            Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
            Assert.AreEqual(0m,final.Frozen);
            Assert.AreEqual(total+supplementPrice,final.Paid);
            Assert.AreEqual(expected+extraFrozen,final.ApprovedRefund);
            CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(e=>e.Party).ToArray());
            CollectionAssert.AreEqual(retained.ToArray(),reviewed.Lines.Where(line=>line.MustRetain).Select(line=>line.Key).ToArray());
            Assert.AreEqual(first.GetProperty("handoffKey").GetGuid(),
                (await Read(HttpMethod.Get,reviewHandoff,Admin)).GetProperty("handoffKey").GetGuid());
            var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                platform=="web"?category:Path.Combine(platform,category),"after-sale-checks.json"),Ct));
            Assert.AreEqual(expected+extraFrozen,checks.GetProperty("expiredFreeze").GetDecimal());
            Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
            var main=await PaymentAsync(orderKey);
            var additional=await PaymentAsync(supplementKey);
            Assert.AreEqual(total,main.Paid);
            Assert.AreEqual(total-expected,main.Earned);
            Assert.AreEqual(expected,main.Amount);
            Assert.AreEqual(0m,main.Residual);
            Assert.AreEqual(supplementPrice,additional.Paid);
            Assert.AreEqual(supplementPrice-extraFrozen,additional.Earned);
            Assert.AreEqual(extraFrozen,additional.Amount??0m);
            Assert.AreEqual(0m,additional.Residual);
            Assert.AreEqual(main.RefundKey,checks.GetProperty("refundKey").GetGuid());
            var receipts=final.RefundReceipts!;
            Assert.HasCount(sampleRefundSupplement?2:1,receipts);
            Assert.AreEqual(main.RefundKey,receipts.Single(r=>!r.IsSupplement).RefundKey);
            if(sampleRefundSupplement)
            {
                Assert.AreEqual(additional.RefundKey,receipts.Single(r=>r.IsSupplement).RefundKey);
                Assert.AreEqual(additional.RefundKey,checks.GetProperty("extraRefundKey").GetGuid());
            }
            await VerifyGatewayRefundAsync(gateway,main.PaymentKey,orderKey,expected);
            await VerifyGatewayRefundAsync(gateway,additional.PaymentKey,supplementKey,extraFrozen);
            await File.WriteAllTextAsync(Path.Combine(artifacts!,$"{platform}-processing.json"),JsonSerializer.Serialize(new
            {
                category,draftKey,orderKey,supplementOrder,sampleRefundSupplement,visits,retained,handOffs=handoffs,
                funds=main,supplementFunds=additional,final,review=reviewed,uiChecks=checks
            },new JsonSerializerOptions{WriteIndented=true}),Ct);
            return;
        }
        var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="按本单已核对的原件或明细处理缺失交付。"});
        Assert.AreEqual(first.GetProperty("handoffKey").GetGuid(),
            (await Read(HttpMethod.Get,reviewHandoff,Admin)).GetProperty("handoffKey").GetGuid());
        await Expect(HttpMethod.Post,Order(orderKey)+"/settle",buyer,HttpStatusCode.Conflict);
        var held=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
        Assert.AreEqual(category is "S19" or "S29" or "S30" or "S31"?expected:total,held);
        var supplementHeld=supplementOrder is {} heldKey?await db.ExecuteScalarAsync<decimal>(
            "SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@heldKey",new{heldKey}):0m;
        Assert.AreEqual(sampleRefundSupplement?6.50m:0m,supplementHeld);
        await Expect(HttpMethod.Post,Seller(keys[^1])+"/work",Owner,HttpStatusCode.Conflict,new{key=Guid.NewGuid(),note="争议期间试图补登记"});
        await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="确认已收到的明细，其余没有交付。"});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey:D}/evidence",Owner,
            new{requestId=Guid.NewGuid(),statement="核对逐项交接、现有交还或签收凭据。"});
        clock.Set(due.AddSeconds(1));
        var review=reviewPath+"/resolve";
        var decision=new{retain=retained,reason="按双方凭据以及订单各项实际交付复核，未交付部分按成交款原路退回。"};
        await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{retain=new List<Guid>{Guid.NewGuid()}});
        var resolved=await Read(HttpMethod.Post,review,Admin,decision);
        Assert.AreEqual(expected+supplementHeld,resolved.GetProperty("approvedRefund").GetDecimal());
        var refundKey=resolved.GetProperty("refundKey").GetGuid();
        await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
        var replayReview=await Read(HttpMethod.Post,review,Admin,decision);
        Assert.AreEqual(refundKey,replayReview.GetProperty("refundKey").GetGuid());
        var funds=await PaymentAsync(orderKey);
        Assert.AreEqual(total,funds.Paid);
        Assert.AreEqual(total-expected,funds.Earned);
        Assert.AreEqual(expected,funds.Amount);
        Assert.AreEqual(0m,funds.Residual);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
            """,new{orderKey}));
        await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,orderKey,expected);
        var closed=await Read(HttpMethod.Post,$"{root}/api/order-dispute-review/{orderKey:D}/refund",Admin,new{refundKey});
        Assert.AreEqual("closed",closed.GetProperty("state").GetString());
        ServiceTestPayment? supplementFunds=null;
        if(supplementOrder is {} extraKey)
        {
            supplementFunds=await PaymentAsync(extraKey);
            Assert.AreEqual(supplementPrice,supplementFunds.Paid);
            Assert.AreEqual(supplementPrice-supplementHeld,supplementFunds.Earned);
            Assert.AreEqual(supplementHeld,supplementFunds.Amount??0m);
            Assert.AreEqual(0m,supplementFunds.Residual);
            await VerifyGatewayRefundAsync(gateway,supplementFunds.PaymentKey,extraKey,supplementHeld);
        }
        var completedPetOrder=category=="S32"?await CompletePetVisitAsync():null;
        var evidence=JsonSerializer.Serialize(new{category,cleaningUnit,draftKey,quoteKey,orderKey,handOffs=handoffs,retained,
            frozen=held,supplementFrozen=supplementHeld,disputeId=dispute.GetProperty("id").GetGuid(),disputeState=closed.GetProperty("state").GetString(),
            funds,supplementQuote,supplementFunds,completedPetOrder,
            first=first.GetProperty("handoffKey").GetGuid()},new JsonSerializerOptions{WriteIndented=true});
        if(!string.IsNullOrWhiteSpace(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            var file=sampleRefundSupplement?$"{category}-missing-supplement-transaction.json":cleaningUnit switch
            {
                "平方米"=>"S19-square-meters-transaction.json",
                "区域"=>"S19-areas-transaction.json",
                _=>$"{category}-transaction.json"
            };
            await File.WriteAllTextAsync(Path.Combine(artifacts,file),evidence,Ct);
        }
        TestContext.WriteLine(evidence);

        async Task<object> CompletePetVisitAsync()
        {
            var slot=clock.GetUtcNow().AddHours(1);
            settings["LocalCommerce:SampleServicePetSlot"]=slot.ToString("O");
            var key=Guid.NewGuid();
            var offer=await Read(HttpMethod.Get,direct,buyer);
            var next=await Read(HttpMethod.Post,direct+"/checkout",buyer,new{requestId=key,expectedTotal=68m,units=1,
                expectedRevision=offer.GetProperty("revision").GetInt64(),location=requestLocation,expectedSlot=offer.GetProperty("slot").GetDateTimeOffset()});
            await pay(next,key);
            clock.Set(slot.AddMinutes(4));
            var view=await Read(HttpMethod.Get,Order(key),buyer);
            var line=view.GetProperty("lines")[0].GetProperty("lineKey").GetGuid();
            var merchant=$"{root}/api/occasion/orders/{key:D}/lines/{line:D}";
            var customer=$"{Order(key)}/lines/{line:D}";
            var handoff=Guid.NewGuid();
            await Read(HttpMethod.Post,merchant+"/handoff",Owner,new{key=handoff,label=$"PET-{key:N}",note="小型犬入店，双方确认体型、基础项目和交接状态"});
            await Read(HttpMethod.Post,$"{customer}/handoff/{handoff:D}/confirm",buyer);
            var work=Guid.NewGuid();
            await Read(HttpMethod.Post,merchant+"/work",Owner,new{key=work,note="完成约定基础洗护与吹干"});
            var proof=Guid.NewGuid();
            await Read(HttpMethod.Post,customer+"/proof",Owner,new{proofKey=proof,unitsDelivered=1,evidence="双方确认归还宠物及最终状态"});
            await Read(HttpMethod.Post,customer+"/accept",buyer,new{proofKey=proof});
            var settled=await Read(HttpMethod.Post,Order(key)+"/settle",buyer);
            Assert.AreEqual(68m,settled.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(0m,settled.GetProperty("approvedRefund").GetDecimal());
            var payment=await PaymentAsync(key);
            Assert.AreEqual(0m,payment.Residual);
            Assert.AreEqual(68m,payment.Earned);
            await VerifyGatewayRefundAsync(gateway,payment.PaymentKey,key,0m);
            return new{handoff,work,proof,payment};
        }

        async Task<JsonElement> Handoff(Guid line,int index,string note)
        {
            var id=Guid.NewGuid();
            var data=await Read(HttpMethod.Post,Seller(line)+"/handoff",Owner,new{key=id,label=$"{category}-{orderKey:N}-{index:00}",note});
            Assert.AreEqual(note,data.GetProperty("conditionNote").GetString());
            await Expect(HttpMethod.Post,Seller(line)+"/work",Owner,HttpStatusCode.Conflict,new{key=Guid.NewGuid(),note="尚未双方核对"});
            await Expect(HttpMethod.Get,Order(orderKey)+$"/lines/{line:D}/handoff",other,HttpStatusCode.NotFound);
            var seen=await Read(HttpMethod.Get,Order(orderKey)+$"/lines/{line:D}/handoff",buyer);
            Assert.AreEqual(id,seen.GetProperty("handoffKey").GetGuid());
            await Read(HttpMethod.Post,Order(orderKey)+$"/lines/{line:D}/handoff/{id:D}/confirm",buyer);
            var confirmed=await Read(HttpMethod.Get,Order(orderKey)+$"/lines/{line:D}/handoff",buyer);
            Assert.AreEqual(JsonValueKind.String,confirmed.GetProperty("confirmedAt").ValueKind);
            handoffs.Add(new{line,record=confirmed});
            if(category=="S29" && platform is not null) laundryIntake.Add(line,confirmed);
            return confirmed;
        }

        async Task Deliver(Guid line,int qty,string note)
        {
            var work=Guid.NewGuid();
            await Read(HttpMethod.Post,Seller(line)+"/work",Owner,new{key=work,note});
            var proof=Guid.NewGuid();
            var linePath=Order(orderKey)+$"/lines/{line:D}";
            await Read(HttpMethod.Post,linePath+"/proof",Owner,new{proofKey=proof,unitsDelivered=qty,evidence=note});
            var seen=await Read(HttpMethod.Get,linePath+"/proof",buyer);
            Assert.AreEqual(qty,seen.GetProperty("unitsDelivered").GetInt32());
            await Read(HttpMethod.Post,linePath+"/accept",buyer,new{proofKey=proof});
            retained.Add(line);
            handoffs.Add(new{line,work,proof,qty,note});
        }

        Task<ServiceTestPayment> PaymentAsync(Guid key)=>db.QuerySingleAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                coalesce((SELECT sum(Amount) FROM dbo.AccountsReceivable WHERE ShopOrderId=o.Id),0) AS Earned,
                r.RefundKey,r.Amount,r.FundTransactionId FROM dbo.ShopOrder o
                JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@key
            """,new{key});

        SampleTestLine QuoteLine(string kind,string terms,int units,decimal price,DateTimeOffset begins)=>
            new(Guid.NewGuid(),kind,terms,Owner,begins,begins.AddMinutes(20),units,price);
        string Seller(Guid line)=>$"{root}/api/occasion/orders/{orderKey:D}/lines/{line:D}";
        static string Quote(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-quotes/{key:D}";
        static string Order(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-orders/{key:D}";

        Task<JsonElement> Read(HttpMethod method,string url,Guid person,object? data=null) =>
            ReadSampleResponseAsync(api,method,url,person,data);

        async Task Expect(HttpMethod method,string url,Guid person,HttpStatusCode status,object? data=null)
        {
            using var response=await SendAsync(api,method,url,person,data);
            Assert.AreEqual(status,response.StatusCode,$"{method} {url} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    private async Task<JsonElement> ReadSampleResponseAsync(HttpClient api,HttpMethod method,string url,Guid person,object? data)
    {
        using var response=await SendAsync(api,method,url,person,data);
        var body=await response.Content.ReadAsStringAsync(Ct);
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{method} {url} {body}");
        using var doc=JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private async Task RunSampleNativeAsync(HttpClient api,string token,string? customerToken=null,string? platforms=null)
    {
        var repository=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_REPO")!;
        var args=new ProcessStartInfo("node")
        {
            UseShellExecute=false,WorkingDirectory=repository,RedirectStandardOutput=true,RedirectStandardError=true
        };
        args.ArgumentList.Add(Path.Combine(repository,"tests","WebApp.UnitTests","listing-three-views-native.cjs"));
        args.Environment["LISTING_FIXTURE_API"]=api.BaseAddress!.AbsoluteUri;
        args.Environment["LISTING_FIXTURE_TOKEN"]=token;
        if(customerToken is not null) args.Environment["LISTING_FIXTURE_CUSTOMER"]=customerToken;
        if(platforms is not null) args.Environment["ESHOP_TEST_LISTING_PLATFORMS"]=platforms;
        using var runner=Process.Start(args)!;
        try
        {
            var stdout=runner.StandardOutput.ReadToEndAsync(Ct);
            var stderr=runner.StandardError.ReadToEndAsync(Ct);
            await runner.WaitForExitAsync(Ct);
            TestContext.WriteLine(await stdout);
            Assert.AreEqual(0,runner.ExitCode,await stderr);
        }
        finally { if(!runner.HasExited) runner.Kill(entireProcessTree:true); }
    }

    private sealed record SampleTestLine(Guid LineKey,string Kind,string Terms,Guid Worker,DateTimeOffset StartsAt,
        DateTimeOffset EndsAt,int Units,decimal UnitPrice);
}
