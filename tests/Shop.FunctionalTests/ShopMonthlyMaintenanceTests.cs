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
    public Task MonthlyMaintenanceS26ConfirmsPaidRepairAndSettlesOrRefundsByVisit()=>VerifyTradeAsync("S26",0);

    [TestMethod]
    public Task S26ListingTrialChecksOutAndVerifiesMonthlyMaintenanceOnThreePlatforms()=>VerifyTradeAsync("S26",0,listingTrial:true);

    [TestMethod]
    public Task MonthlyMaintenanceS26AfterSaleOnThreePlatforms()=>VerifyTradeAsync("S26",0,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task MonthlyMaintenanceS26RenewsSeparatelyAndPreservesResponseClock()=>VerifyTradeAsync("S26",0,maintenanceRenewal:true);

    [TestMethod]
    public Task MonthlyMaintenanceS26RenewalAndFaultsOnThreePlatforms() =>
        VerifyTradeAsync("S26",0,fulfillmentUi:true,afterSaleScreens:true,maintenanceRenewal:true);

    private async Task VerifyMonthlyMaintenanceAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool listingTrial,string? afterSaleClockKey,bool maintenanceRenewal)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string sellerQuotes=root+"/api/occasion/quotes";
        const decimal baseFee=180m;
        const decimal visitFee=90m;
        const decimal repairFee=120m;
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Single(t=>t.Code=="S26");
        var fields=template.Fields.Where(field=>field.Required).ToDictionary(field=>field.Key,Sample);
        fields["description"]="门店设备月度巡检";
        fields["scope"]="冷藏柜温度、密封、电源检查和异常登记";
        fields["months"]="1";
        fields["visits"]="2";
        fields["response_hours"]="4";
        fields["monthly_fee"]="180";
        fields["parts"]="人工按工时，配件按件分别列示，客户确认并支付后施工";
        fields["delivery"]="每次提交巡检报告，月末核对已完成和漏检记录";
        var draftKey=Guid.NewGuid();
        var draft=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey}",Owner,new SaveListingEditDraft("S26",template.Version,template.Example,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength(),draft.GetProperty("missingFields").ToString());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S26"]=draftKey.ToString("D");
        var now=clock.GetUtcNow();
        var localOffset=TimeSpan.FromHours(8);
        var periodStart=new DateTimeOffset(now.ToOffset(localOffset).Date.AddHours(8),localOffset).ToUniversalTime();
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        if(maintenanceRenewal)
        {
            var local=now.ToOffset(localOffset);
            var firstOfNextMonth=new DateTimeOffset(local.Year,local.Month,1,0,0,0,localOffset).AddMonths(1).ToUniversalTime();
            if(afterSaleClockKey is not null)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
                foreach(var (platform,index) in new[]{"web","windows","android"}.Select((platform,index)=>(platform,index)))
                {
                    if(Environment.GetEnvironmentVariable("ESHOP_TEST_S26_ACCEPTANCE_PLATFORM") is { } selected && selected!=platform) continue;
                    clock.Set(now);
                    var platformReceipt=await VerifyRenewalScreensAsync(firstOfNextMonth.AddHours(index*4),platform);
                    await SaveAsync(Path.Combine(artifacts!,platform+"-renewal-and-response.json"),platformReceipt);
                }
                return;
            }
            var receipt=await VerifyRenewalAndFaultsAsync(firstOfNextMonth);
            if(!string.IsNullOrWhiteSpace(artifacts))
                await SaveAsync(Path.Combine(artifacts,"S26-renewal-and-response.json"),receipt);
            return;
        }
        if(afterSaleClockKey is not null)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            Directory.CreateDirectory(artifacts!);
            var platforms=new[]{"web","windows","android"};
            for(var index=0;index<platforms.Length;index++)
            {
                clock.Set(now);
                await BookAndVerifyAsync(periodStart.AddHours(index*4),disputed:true,platforms[index]);
            }
        }
        else if(listingTrial)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            var plans=new Dictionary<string,MaintenancePlan>
            {
                ["web"]=await OfferAsync(periodStart,checkPricing:true),
                ["windows"]=await OfferAsync(periodStart.AddHours(4),checkPricing:false),
                ["android"]=await OfferAsync(periodStart.AddHours(8),checkPricing:false)
            };
            await PlaceOrdersAsync(artifacts!,plans);
            foreach(var (platform,plan) in plans)
            {
                clock.Set(now);
                var path=platform=="web"?Path.Combine(artifacts!,"web","order.json"):Path.Combine(artifacts!,platform,"S26","order.json");
                var placed=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path,Ct));
                Assert.AreEqual(draftKey,placed.GetProperty("draftKey").GetGuid());
                Assert.AreEqual(baseFee,placed.GetProperty("total").GetDecimal());
                var order=placed.GetProperty("orderKey").GetGuid();
                var approved=await Read(HttpMethod.Get,Quote(plan.QuoteKey),buyer);
                Assert.AreEqual(JsonValueKind.String,approved.GetProperty("approvedAt").ValueKind);
                var evidence=await VerifyMonthlyOrder(plan,order,platform=="android");
                await SaveAsync(Path.Combine(artifacts!,platform+"-processing.json"),evidence);
            }
        }
        else
        {
            await BookAndVerifyAsync(periodStart,disputed:false);
            clock.Set(now);
            await BookAndVerifyAsync(periodStart.AddHours(4),disputed:true);
        }

        async Task<MaintenancePlan> OfferAsync(DateTimeOffset period,bool checkPricing,Guid? previous=null,int shiftHours=0)
        {
            var due=period.ToOffset(localOffset).AddMonths(1).ToUniversalTime();
            var slots=new[]{1,14}.Select(day=>new MaintenanceVisit(Guid.NewGuid(),period.AddDays(day).AddHours(shiftHours))).ToArray();
            var visits=slots.Select(slot=>new{lineKey=slot.LineKey,kind="MaintenanceVisit",terms="冷藏柜巡检",
                worker=Owner,startsAt=slot.StartsAt,endsAt=slot.StartsAt.AddHours(3),units=1,unitPrice=visitFee}).ToArray();
            var quoteKey=Guid.NewGuid();
            var offer=new{quoteKey,category="S26",buyer,title=template.Example,location="隔离门店",dueAt=due,draftKey,lines=visits,
                maintenancePeriodStart=period,maintenancePreviousOrderKey=previous};
            if(checkPricing)
            {
                await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.NotFound,offer with{draftKey=Guid.NewGuid()});
                await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=visits[..1]});
                await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{visits[0] with{unitPrice=visitFee+1},visits[1]}});
            }
            var quote=await Read(HttpMethod.Post,sellerQuotes,Owner,offer);
            Assert.AreEqual(baseFee,quote.GetProperty("total").GetDecimal());
            if(previous.HasValue)
            {
                var terms=quote.GetProperty("maintenance");
                Assert.AreEqual(previous.Value,terms.GetProperty("previousOrderKey").GetGuid());
                Assert.AreEqual(period,terms.GetProperty("periodStart").GetDateTimeOffset());
                Assert.AreEqual(4,terms.GetProperty("responseHours").GetInt32());
                await Expect(HttpMethod.Post,sellerQuotes,Owner,HttpStatusCode.Conflict,
                    offer with{quoteKey=Guid.NewGuid(),maintenancePeriodStart=period.AddDays(1)});
            }
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=baseFee-0.01m});
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",outsider,HttpStatusCode.NotFound,new{expectedTotal=baseFee});
            return new(quoteKey,period,due,slots);
        }

        async Task<object> VerifyRenewalScreensAsync(DateTimeOffset firstMonth,string platform)
        {
            var previous=await OfferAsync(firstMonth,checkPricing:false);
            var order1=Guid.NewGuid();
            var quote1=Quote(previous.QuoteKey);
            await Read(HttpMethod.Post,quote1+"/approve",buyer,new{expectedTotal=baseFee});
            await pay(await Read(HttpMethod.Post,quote1+"/checkout",buyer,new{requestId=order1,expectedTotal=baseFee}),order1);
            var next=await OfferAsync(previous.Due,checkPricing:false,previous:order1);
            await Expect(HttpMethod.Post,Quote(next.QuoteKey)+"/checkout",buyer,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),expectedTotal=baseFee});

            Task ui=Task.CompletedTask;
            Guid order2=Guid.Empty;
            ServiceTestPayment? paidBefore=null;
            try
            {
                var firstReceipt=await VerifyMonthlyOrder(previous,order1,disputed:true,alreadyPaid:true,beforeDisputeRefund:async()=>
                {
                    clock.Set(previous.Due.AddMinutes(-1));
                    ui=RunTimedFulfillmentScreensAsync(api,actors,"S26",platform,order1,Path.Combine(artifacts!,platform,"maintenance-months"),new
                    {
                        afterSale=true,maintenanceMonths=true,clockKey=afterSaleClockKey,
                        reviewerToken=platform=="web"?null:actors["reviewer"].Token,
                        previousDue=previous.Due,respondPreviousAt=previous.Due.AddMinutes(30),respondNextAt=previous.Due.AddHours(5).AddMinutes(1)
                    });
                    await WaitForUiAsync(async()=>
                    {
                        order2=await db.ExecuteScalarAsync<Guid>("""
                            SELECT o.ShopOrderKey FROM dbo.OccasionOrder a JOIN dbo.ShopOrder o ON o.Id=a.OrderId WHERE a.QuoteKey=@quote
                            """,new{quote=next.QuoteKey});
                        return order2!=Guid.Empty;
                    });
                    Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>(
                        "SELECT ConfirmedPaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@order2",new{order2}));
                    await Expect(HttpMethod.Post,$"{root}/commerce/occasion-orders/{order2:D}/maintenance-faults",buyer,HttpStatusCode.Conflict,
                        new{faultKey=Guid.NewGuid(),equipment="付款前",description="尚未支付"});
                    await WaitForUiAsync(() => Task.FromResult(clock.GetUtcNow()>=previous.Due));
                    var payment=await Read(HttpMethod.Post,$"{root}/commerce/payment/{order2:D}",buyer);
                    await pay(payment,order2);
                    paidBefore=await Funds(order2);
                    Assert.AreEqual(baseFee,paidBefore.Paid);
                });
                await ui;
                var paidAfter=await Funds(order2);
                Assert.AreEqual(paidBefore,paidAfter);
                await VerifyGatewayRefundAsync(gateway,paidAfter.PaymentKey,order2,0m);

                var previousStatus=await Workspace(order1);
                var nextStatus=await Workspace(order2);
                Assert.AreEqual(visitFee,previousStatus.ApprovedRefund);
                Assert.AreEqual(baseFee,previousStatus.Maintenance!.Renewal!.Paid);
                Assert.AreEqual(order1,nextStatus.Maintenance!.PreviousOrderKey);
                var firstFault=previousStatus.Maintenance.Faults.Single();
                var nextFault=nextStatus.Maintenance.Faults.Single();
                Assert.AreEqual("RespondedOnTime",firstFault.Status);
                Assert.AreEqual(1860L,firstFault.ElapsedSeconds);
                Assert.AreEqual("RespondedLate",nextFault.Status);
                Assert.AreEqual(18000L,nextFault.ElapsedSeconds);
                Assert.AreEqual(3600L,nextFault.OverdueSeconds);
                Assert.IsNotNull(nextFault.OverdueRecordedAt);
                await Expect(HttpMethod.Get,$"{root}/commerce/occasion-orders/{order1:D}/maintenance-faults/{nextFault.FaultKey:D}",buyer,HttpStatusCode.NotFound);
                var secondReceipt=await VerifyMonthlyOrder(next,order2,disputed:false,alreadyPaid:true);
                return new{category="S26",platform,order1,order2,firstMonth=firstReceipt,secondMonth=secondReceipt,
                    paidBefore,paidAfter,timing=new{firstFault,nextFault},refund=previousStatus.RefundKey};
            }
            finally
            {
                if(!ui.IsCompleted) await ui;
            }

            async Task WaitForUiAsync(Func<Task<bool>> condition)
            {
                var deadline=DateTimeOffset.UtcNow.AddMinutes(4);
                while(!await condition())
                {
                    if(ui.IsCompleted) await ui;
                    Assert.IsTrue(!ui.IsCompleted && DateTimeOffset.UtcNow<deadline,"续单页未完成当前操作。");
                    await Task.Delay(200,Ct);
                }
            }

            async Task<OrderAfterSaleView> Workspace(Guid key) =>
                (await Read(HttpMethod.Get,OrderAfterSale.ViewPath(1,key,OrderAfterSaleRole.Buyer),buyer))
                    .Deserialize<OrderAfterSaleView>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }

        async Task<object> VerifyRenewalAndFaultsAsync(DateTimeOffset firstMonth)
        {
            var first=await OfferAsync(firstMonth,checkPricing:true);
            var order1=Guid.NewGuid();
            var quote1=Quote(first.QuoteKey);
            await Read(HttpMethod.Post,quote1+"/approve",buyer,new{expectedTotal=baseFee});
            await pay(await Read(HttpMethod.Post,quote1+"/checkout",buyer,new{requestId=order1,expectedTotal=baseFee}),order1);

            var prompt=new{faultKey=Guid.NewGuid(),equipment="冷藏柜 A01",description="温度显示异常，门店请求安排核查。"};
            await Expect(HttpMethod.Post,BuyerFault(order1),buyer,HttpStatusCode.Conflict,prompt);
            clock.Set(firstMonth);
            var timelyOpened=await Read(HttpMethod.Post,BuyerFault(order1),buyer,prompt);
            Assert.AreEqual(firstMonth,timelyOpened.GetProperty("openedAt").GetDateTimeOffset());
            Assert.AreEqual(firstMonth.AddHours(4),timelyOpened.GetProperty("dueAt").GetDateTimeOffset());
            await Expect(HttpMethod.Get,$"{BuyerFault(order1)}/{prompt.faultKey:D}",outsider,HttpStatusCode.NotFound);
            clock.Set(firstMonth.AddMinutes(90));
            var timelyPath=$"{WorkerFault(order1,prompt.faultKey)}/respond";
            await Expect(HttpMethod.Post,timelyPath,Owner,HttpStatusCode.BadRequest,new{response="收到"});
            await Expect(HttpMethod.Post,timelyPath,Owner,HttpStatusCode.BadRequest,
                new{responseKind="Dispatch",response="尝试未提供预约时间的安排。"});
            var timely=await Read(HttpMethod.Post,timelyPath,Owner,
                new{responseKind="RemoteGuidance",response="电话指导门店核对温控设定并清理进风口。"});
            Assert.AreEqual("RespondedOnTime",timely.GetProperty("status").GetString());
            Assert.AreEqual(5400,timely.GetProperty("elapsedSeconds").GetInt32());
            Assert.AreEqual(JsonValueKind.Null,timely.GetProperty("overdueRecordedAt").ValueKind);

            var order2=Guid.NewGuid();
            MaintenancePlan? renewed=null;
            ServiceTestPayment? paidBeforePriorRefund=null;
            JsonElement? renewalApproval=null,crossMonthOpened=null,lateOpened=null;
            var carry=new{faultKey=Guid.NewGuid(),equipment="冷藏柜 A02",description="月末发现报警灯常亮，请安排排查。"};
            var late=new{faultKey=Guid.NewGuid(),equipment="冷藏柜 A03",description="续单设备出现间歇报警。"};
            var firstReceipt=await VerifyMonthlyOrder(first,order1,disputed:true,alreadyPaid:true,beforeDisputeRefund:async()=>
            {
                renewed=await OfferAsync(first.Due,checkPricing:false,previous:order1);
                var duplicateQuote=await OfferAsync(first.Due,checkPricing:false,previous:order1,shiftHours:4);
                var path=Quote(renewed.QuoteKey);
                var expected=new{expectedTotal=baseFee};
                var checkout=new{requestId=order2,expectedTotal=baseFee};
                await Expect(HttpMethod.Post,path+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
                renewalApproval=await Read(HttpMethod.Post,path+"/approve",buyer,expected);
                Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("""
                    SELECT count(*)::int FROM dbo.OccasionOrder WHERE QuoteKey=@q
                    """,new{q=renewed.QuoteKey}));
                await Read(HttpMethod.Post,Quote(duplicateQuote.QuoteKey)+"/approve",buyer,expected);
                var newPayment=await Read(HttpMethod.Post,path+"/checkout",buyer,checkout);
                Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>(
                    "SELECT ConfirmedPaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@order2",new{order2}));
                await Expect(HttpMethod.Post,Quote(duplicateQuote.QuoteKey)+"/checkout",buyer,HttpStatusCode.Conflict,
                    new{requestId=Guid.NewGuid(),expectedTotal=baseFee});

                clock.Set(first.Due.AddMinutes(-1));
                crossMonthOpened=await Read(HttpMethod.Post,BuyerFault(order1),buyer,carry);
                Assert.AreEqual(first.Due.AddHours(4).AddMinutes(-1),crossMonthOpened.Value.GetProperty("dueAt").GetDateTimeOffset());
                clock.Set(first.Due);
                await Expect(HttpMethod.Post,BuyerFault(order2),buyer,HttpStatusCode.Conflict,late);
                await Expect(HttpMethod.Post,BuyerFault(order1),buyer,HttpStatusCode.Conflict,late);
                await pay(newPayment,order2);
                paidBeforePriorRefund=await Funds(order2);
                Assert.AreEqual(baseFee,paidBeforePriorRefund.Paid);
                Assert.AreEqual(baseFee,paidBeforePriorRefund.Residual);
                lateOpened=await Read(HttpMethod.Post,BuyerFault(order2),buyer,late);
                Assert.AreEqual(first.Due,lateOpened.Value.GetProperty("openedAt").GetDateTimeOffset());
                Assert.AreEqual(first.Due.AddHours(4),lateOpened.Value.GetProperty("dueAt").GetDateTimeOffset());
                await Expect(HttpMethod.Get,$"{BuyerFault(order1)}/{late.faultKey:D}",buyer,HttpStatusCode.NotFound);
            });

            var afterPriorRefund=await Funds(order2);
            Assert.AreEqual(paidBeforePriorRefund,afterPriorRefund);
            Assert.AreNotEqual((await Funds(order1)).PaymentKey,afterPriorRefund.PaymentKey);
            await VerifyGatewayRefundAsync(gateway,afterPriorRefund.PaymentKey,order2,0m);

            clock.Set(first.Due.AddMinutes(30));
            var carried=await Read(HttpMethod.Post,$"{WorkerFault(order1,carry.faultKey)}/respond",Owner,
                new{responseKind="Dispatch",response="与门店核对旧月报障，安排现场复查报警电路。",scheduledVisitAt=first.Due.AddHours(2)});
            Assert.AreEqual("RespondedOnTime",carried.GetProperty("status").GetString());
            Assert.AreEqual(1860,carried.GetProperty("elapsedSeconds").GetInt32());
            Assert.AreEqual(first.Due.AddMinutes(30),carried.GetProperty("respondedAt").GetDateTimeOffset());

            var deadline=first.Due.AddHours(4);
            var latePath=$"{BuyerFault(order2)}/{late.faultKey:D}";
            var type=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="PlatformAdmin.API")
                .GetType("eShop.PlatformAdmin.API.HostedShopCommerce",throwOnError:true)!;
            var mark=type.GetMethod("MarkOverdueMaintenanceFaultsAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
            Task<int> Sweep()=>(Task<int>)mark.Invoke(null,[db,clock.GetUtcNow(),Ct])!;
            clock.Set(deadline);
            Assert.AreEqual(0,await Sweep());
            var atDeadline=await Read(HttpMethod.Get,latePath,buyer);
            Assert.AreEqual("AwaitingResponse",atDeadline.GetProperty("status").GetString());
            clock.Set(deadline.AddSeconds(1));
            Assert.AreEqual(1,await Sweep());
            Assert.AreEqual(0,await Sweep());
            var overdue=await Read(HttpMethod.Get,latePath,buyer);
            Assert.AreEqual("Overdue",overdue.GetProperty("status").GetString());
            Assert.AreEqual(deadline.AddSeconds(1),overdue.GetProperty("overdueRecordedAt").GetDateTimeOffset());
            clock.Set(deadline.AddHours(1));
            var response=new{responseKind="Dispatch",response="已通知门店切换备用柜，安排工程师核查报警记录。",scheduledVisitAt=deadline.AddHours(3)};
            var respond=$"{WorkerFault(order2,late.faultKey)}/respond";
            var replies=await Task.WhenAll(Read(HttpMethod.Post,respond,Owner,response),Read(HttpMethod.Post,respond,Owner,response));
            Assert.AreEqual(replies[0].GetRawText(),replies[1].GetRawText());
            var responded=replies[0];
            Assert.AreEqual("RespondedLate",responded.GetProperty("status").GetString());
            Assert.AreEqual(18000,responded.GetProperty("elapsedSeconds").GetInt32());
            Assert.AreEqual(3600,responded.GetProperty("overdueSeconds").GetInt32());
            Assert.AreEqual(deadline.AddHours(3),responded.GetProperty("scheduledVisitAt").GetDateTimeOffset());
            Assert.AreEqual(deadline.AddSeconds(1),responded.GetProperty("overdueRecordedAt").GetDateTimeOffset());
            clock.Set(deadline.AddHours(2));
            await Expect(HttpMethod.Post,respond,Owner,HttpStatusCode.Conflict,response with{response="不能覆盖首次响应"});
            var stopped=await Read(HttpMethod.Get,latePath,buyer);
            Assert.AreEqual(responded.GetRawText(),stopped.GetRawText());
            Assert.AreEqual(0,await Sweep());

            var secondReceipt=await VerifyMonthlyOrder(renewed!,order2,disputed:false,alreadyPaid:true);
            return new{category="S26",firstMonth=firstReceipt,secondMonth=secondReceipt,renewalApproval,paidBeforePriorRefund,afterPriorRefund,
                timing=new{timelyOpened,timely,crossMonthOpened,carried,lateOpened,atDeadline,overdue,responded,stopped},
                guards=new{requiresSeparateApproval=true,noOrderAtApproval=true,noPaymentAtCheckout=true,
                    duplicateRenewalRejected=true,noReportBeforePayment=true,expiredMonthRejected=true,crossOrderTicketRejected=true,
                    bareAcknowledgementRejected=true,dispatchWithoutScheduleRejected=true}};

            static string BuyerFault(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-orders/{key:D}/maintenance-faults";
            static string WorkerFault(Guid key,Guid fault)=>$"/api/hosted-shops/1/api/occasion/orders/{key:D}/maintenance-faults/{fault:D}";
        }

        async Task BookAndVerifyAsync(DateTimeOffset period,bool disputed,string? afterSalePlatform=null)
        {
            var plan=await OfferAsync(period,checkPricing:true);
            var order=Guid.NewGuid();
            var quotePath=Quote(plan.QuoteKey);
            var checkout=new{requestId=order,expectedTotal=baseFee};
            await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
            await Read(HttpMethod.Post,quotePath+"/approve",buyer,new{expectedTotal=baseFee});
            await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
            var evidence=await VerifyMonthlyOrder(plan,order,disputed,afterSalePlatform);
            if(!string.IsNullOrWhiteSpace(artifacts))
            {
                Directory.CreateDirectory(artifacts);
                var name=afterSalePlatform is not null?afterSalePlatform+"-processing.json":
                    disputed?"S26-missed-visit-refund.json":"S26-monthly-acceptance.json";
                await SaveAsync(Path.Combine(artifacts,name),evidence);
            }
        }

        async Task PlaceOrdersAsync(string directory,Dictionary<string,MaintenancePlan> plans)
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
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code="S26",draftKey,quote=plans["web"].QuoteKey,revision,total=baseFee,cover,quantity=1})
            },listingWorkspace:true);
            await SaveAsync(Path.Combine(directory,"web-receipts.json"),new[]{new{code="S26",draftKey,templateVersion=template.Version,
                second=image,trial=new{windows=plans["windows"].QuoteKey,android=plans["android"].QuoteKey}}});
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
        }

        async Task<object> VerifyMonthlyOrder(MaintenancePlan plan,Guid order,bool disputed,string? afterSalePlatform=null,bool alreadyPaid=false,Func<Task>? beforeDisputeRefund=null)
        {
            var (quoteKey,period,due,visits)=plan;
            var orderPath=$"{root}/commerce/occasion-orders/{order:D}";
            var first=visits[0].LineKey;
            var second=visits[1].LineKey;
            if(!alreadyPaid)
            {
                await Expect(HttpMethod.Post,Seller(first)+"/handoff",Owner,HttpStatusCode.Conflict,
                    new{key=Guid.NewGuid(),label="未付款交接",note="基础费尚未到账"});
                var pending=await Read(HttpMethod.Post,$"{root}/commerce/payment/{order:D}",buyer);
                await pay(pending,order);
            }
            Assert.AreEqual(quoteKey,(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("quoteKey").GetGuid());
            var allocations=(await db.QueryAsync<MaintenanceAllocation>("""
                SELECT l.LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrder o JOIN dbo.OccasionOrderLine l ON l.OrderId=o.Id
                JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId WHERE o.ShopOrderKey=@order
                """,new{order})).ToDictionary(line=>line.LineKey,line=>line.Amount);
            CollectionAssert.AreEqual(new[]{visitFee,visitFee},new[]{allocations[first],allocations[second]});
            clock.Set(visits[0].StartsAt);
            var firstHandoff=await CheckIn(first);
            var repairQuoteKey=Guid.NewGuid();
            var repairOrder=Guid.NewGuid();
            var chargeQuote=Quote(repairQuoteKey);
            var repair=new{quoteKey=repairQuoteKey,amount=repairFee,terms="更换冷藏柜密封条并调整门体",
                maintenanceCharges=new[]{
                    new{kind="MaintenanceLabor",description="更换及调整人工",quantity=2,unitPrice=40m},
                    new{kind="MaintenancePart",description="冷藏柜密封条",quantity=2,unitPrice=20m}}};
            await Expect(HttpMethod.Post,Seller(first)+"/supplement",Owner,HttpStatusCode.Conflict,repair with{amount=119m});
            var extra=await Read(HttpMethod.Post,Seller(first)+"/supplement",Owner,repair);
            var charges=extra.GetProperty("lines").EnumerateArray().ToDictionary(x=>x.GetProperty("kind").GetString()!);
            Assert.AreEqual(2,charges.Count);
            Assert.AreEqual(repairFee,extra.GetProperty("total").GetDecimal());
            Assert.AreEqual(40m,charges["MaintenanceLabor"].GetProperty("unitPrice").GetDecimal());
            Assert.AreEqual(20m,charges["MaintenancePart"].GetProperty("unitPrice").GetDecimal());
            Assert.AreEqual(2,charges["MaintenanceLabor"].GetProperty("units").GetInt32());
            Assert.AreEqual(2,charges["MaintenancePart"].GetProperty("units").GetInt32());
            var chargeKeys=charges.Values.Select(line=>line.GetProperty("lineKey").GetGuid()).ToArray();
            var work=new{key=Guid.NewGuid(),note="巡检后更换密封条两件，调整门体",maintenanceCharges=chargeKeys};
            var repairCheckout=new{requestId=repairOrder,expectedTotal=repairFee};
            await Expect(HttpMethod.Post,Seller(first)+"/work",Owner,HttpStatusCode.Conflict,work);
            await Expect(HttpMethod.Post,chargeQuote+"/checkout",buyer,HttpStatusCode.Conflict,repairCheckout);
            await Expect(HttpMethod.Post,chargeQuote+"/approve",outsider,HttpStatusCode.NotFound,new{expectedTotal=repairFee});
            await Expect(HttpMethod.Post,chargeQuote+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=repairFee-0.01m});
            await Read(HttpMethod.Post,chargeQuote+"/approve",buyer,new{expectedTotal=repairFee});
            var repairPayment=await Read(HttpMethod.Post,chargeQuote+"/checkout",buyer,repairCheckout);
            await Expect(HttpMethod.Post,Seller(first)+"/work",Owner,HttpStatusCode.Conflict,work);
            await Expect(HttpMethod.Get,$"{root}/commerce/orders/{repairOrder:D}/dispute/workspace",buyer,HttpStatusCode.NotFound);
            await pay(repairPayment,repairOrder);
            await Expect(HttpMethod.Post,Seller(first)+"/work",Owner,HttpStatusCode.Conflict,work with{maintenanceCharges=chargeKeys[..1]});
            clock.Set(visits[0].StartsAt.AddHours(2));
            await Read(HttpMethod.Post,Seller(first)+"/work",Owner,work);
            var firstProof=await Report(first,"冷藏柜温度正常，故障修复后试机通过");
            var firstFunds=await Funds(order);
            var pendingRepairFunds=await Funds(repairOrder);
            Assert.AreEqual(visitFee,firstFunds.Earned);
            Assert.AreEqual(allocations[second],firstFunds.Residual);
            Assert.AreEqual(repairFee,pendingRepairFunds.Residual);
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);

            Guid? secondHandoff=null,secondWork=null,secondProof=null,caseId=null,refundKey=null;
            Guid? buyerEvidence=null,merchantEvidence=null;
            decimal frozen=0m;
            string? disputeState=null;
            OrderAfterSaleView? final=null;
            OrderAfterSaleView? reviewRecord=null;
            JsonElement? uiChecks=null;
            if(afterSalePlatform is not null)
            {
                clock.Set(visits[1].StartsAt.AddHours(3).AddMinutes(1));
                Assert.IsTrue(clock.GetUtcNow()<due);
                await VerifyGatewayRefundAsync(gateway,firstFunds.PaymentKey,order,0m);
                await VerifyGatewayRefundAsync(gateway,pendingRepairFunds.PaymentKey,repairOrder,0m);
                var output=Path.Combine(artifacts!,afterSalePlatform,"after-sale");
                var visitDetails=visits.Select(visit=>new{key=visit.LineKey,share=allocations[visit.LineKey],accepted=visit.LineKey==first}).ToArray();
                await RunTimedFulfillmentScreensAsync(api,actors,"S26",afterSalePlatform,order,output,new
                {
                    afterSale=true,clockKey=afterSaleClockKey,due,afterDue=due.AddSeconds(1),line=first,missing=second,visits=visitDetails,proofKey=firstProof,
                    buyerToken=afterSalePlatform=="web"?actors["customer"].Token:null,
                    reviewerToken=afterSalePlatform=="web"?null:actors["reviewer"].Token
                });
                var salePath=$"{root}/commerce/orders/{order:D}/dispute/workspace";
                var reviewPath=$"{root}/api/order-dispute-review/{order:D}/workspace";
                var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                final=(await Read(HttpMethod.Get,salePath,buyer)).Deserialize<OrderAfterSaleView>(options)!;
                reviewRecord=(await Read(HttpMethod.Get,reviewPath,Admin)).Deserialize<OrderAfterSaleView>(options)!;
                Assert.IsTrue(final.Closed && final.RefundedAt.HasValue);
                Assert.AreEqual(baseFee,final.Paid);
                Assert.AreEqual(0m,final.Frozen);
                Assert.AreEqual(visitFee,final.ApprovedRefund);
                Assert.AreEqual(firstProof,reviewRecord.Lines.Single(line=>line.MustRetain).ProofKey);
                CollectionAssert.AreEqual(new[]{first,second},reviewRecord.Lines.Select(line=>line.Key).ToArray());
                CollectionAssert.AreEqual(new[]{visitFee,visitFee},reviewRecord.Lines.Select(line=>line.Allocation).ToArray());
                CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},final.Evidence.Select(item=>item.Party).ToArray());
                await Expect(HttpMethod.Get,salePath,outsider,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
                var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                    afterSalePlatform=="web"?"S26":Path.Combine(afterSalePlatform,"S26"),"after-sale-checks.json"),Ct));
                Assert.AreEqual(visitFee,checks.GetProperty("expiredFreeze").GetDecimal());
                Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
                Assert.AreEqual(final.RefundKey,checks.GetProperty("refundKey").GetGuid());
                uiChecks=checks;
                caseId=final.CaseId;
                refundKey=final.RefundKey;
                disputeState="closed";
                frozen=checks.GetProperty("expiredFreeze").GetDecimal();
            }
            else if(disputed)
            {
                clock.Set(visits[1].StartsAt.AddHours(3).AddMinutes(1));
                var dispute=$"{root}/commerce/orders/{order}/dispute";
                caseId=(await Read(HttpMethod.Post,dispute,buyer,new{reason="核对第二次漏检及已验收维修明细"})).GetProperty("id").GetGuid();
                await Expect(HttpMethod.Post,Seller(second)+"/handoff",Owner,HttpStatusCode.Conflict,
                    new{key=Guid.NewGuid(),label=$"S26-{second:N}",note="争议期间尝试补录到场"});
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                await Expect(HttpMethod.Post,$"{root}/commerce/occasion-orders/{repairOrder}/settle",buyer,HttpStatusCode.Conflict);
                frozen=(await Funds(order)).Residual;
                Assert.AreEqual(allocations[second],frozen);
                Assert.AreEqual(repairFee,(await Funds(repairOrder)).Residual);
                await VerifyGatewayRefundAsync(gateway,firstFunds.PaymentKey,order,0m);
                await VerifyGatewayRefundAsync(gateway,pendingRepairFunds.PaymentKey,repairOrder,0m);
                buyerEvidence=Guid.NewGuid();
                merchantEvidence=Guid.NewGuid();
                await Read(HttpMethod.Post,dispute+"/evidence",buyer,new{requestId=buyerEvidence,statement="首检和维修已验收，第二次巡检未收到报告"});
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{order}/evidence",Owner,new{requestId=merchantEvidence,statement="第二次未巡检，同意按成交明细退款"});
                var review=$"{root}/api/occasion-review/{order}/resolve";
                var decision=new{retain=new[]{first},reason="首检及已付维修有验收凭据，漏检原路退款"};
                await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision);
                if(beforeDisputeRefund is not null) await beforeDisputeRefund();
                clock.Set(due.AddSeconds(1));
                await Expect(HttpMethod.Post,review,Owner,HttpStatusCode.Forbidden,decision);
                await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{retain=new[]{first,second}});
                var result=await Read(HttpMethod.Post,review,Admin,decision);
                Assert.AreEqual(visitFee,result.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(frozen,result.GetProperty("approvedRefund").GetDecimal());
                refundKey=result.GetProperty("refundKey").GetGuid();
                await wait(async()=>await db.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
                Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,decision)).GetProperty("refundKey").GetGuid());
                var close=$"{root}/api/order-dispute-review/{order}/refund";
                disputeState=(await Read(HttpMethod.Post,close,Admin,new{refundKey})).GetProperty("state").GetString();
                Assert.AreEqual("closed",disputeState);
                Assert.AreEqual(disputeState,(await Read(HttpMethod.Post,close,Admin,new{refundKey})).GetProperty("state").GetString());
            }
            else
            {
                clock.Set(visits[1].StartsAt);
                secondHandoff=await CheckIn(second);
                secondWork=Guid.NewGuid();
                await Read(HttpMethod.Post,Seller(second)+"/work",Owner,new{key=secondWork,note="按计划复检，无异常或收费加项"});
                secondProof=await Report(second,"双次巡检完成，第二次温度及运行状态符合约定");
                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                clock.Set(due.AddSeconds(1));
                var result=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
                Assert.AreEqual(baseFee,result.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(0m,result.GetProperty("approvedRefund").GetDecimal());
            }
            var monthlyFunds=await Funds(order);
            var repairFunds=await Funds(repairOrder);
            Assert.AreEqual(baseFee,monthlyFunds.Paid);
            Assert.AreEqual(repairFee,repairFunds.Paid);
            Assert.AreEqual(disputed?visitFee:baseFee,monthlyFunds.Earned);
            Assert.AreEqual(disputed?visitFee:0m,monthlyFunds.Amount??0m);
            Assert.AreEqual(repairFee,repairFunds.Earned);
            Assert.AreEqual(0m,monthlyFunds.Residual);
            Assert.AreEqual(0m,repairFunds.Residual);
            Assert.AreEqual(firstFunds.PaymentKey,monthlyFunds.PaymentKey);
            await VerifyGatewayRefundAsync(gateway,monthlyFunds.PaymentKey,order,disputed?visitFee:0m);
            await VerifyGatewayRefundAsync(gateway,repairFunds.PaymentKey,repairOrder,0m);
            var refundCount=await db.ExecuteScalarAsync<int>("""
                SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@order
                """,new{order});
            Assert.AreEqual(disputed?1:0,refundCount);
            return new{category="S26",draftKey,quoteKey,order,repairQuoteKey,repairOrder,charges,period,due,allocations,
                visits,firstHandoff,firstWork=work.key,firstProof,secondHandoff,secondWork,secondProof,caseId,disputeState,frozen,
                buyerEvidence,merchantEvidence,refundKey,refundCount,monthlyFunds,repairFunds,final,reviewRecord,uiChecks,
                repairChecks=new{unconfirmedWork=409,confirmedUnpaidWork=409,paidIncompleteCharges=409,confirmedPaidWork=200}};

            string Seller(Guid line)=>$"{root}/api/occasion/orders/{order}/lines/{line}";
            async Task<Guid> CheckIn(Guid line)
            {
                var handoff=Guid.NewGuid();
                await Read(HttpMethod.Post,Seller(line)+"/handoff",Owner,new{key=handoff,label=$"S26-{line:N}",note="现场核对冷藏柜设备及检查清单"});
                await Read(HttpMethod.Post,$"{orderPath}/lines/{line}/handoff/{handoff}/confirm",buyer);
                return handoff;
            }
            async Task<Guid> Report(Guid line,string evidence)
            {
                var proofKey=Guid.NewGuid();
                var path=$"{orderPath}/lines/{line}";
                await Read(HttpMethod.Post,path+"/proof",Owner,new{proofKey,unitsDelivered=1,evidence});
                await Expect(HttpMethod.Post,path+"/accept",Owner,HttpStatusCode.NotFound,new{proofKey});
                await Task.WhenAll(Read(HttpMethod.Post,path+"/accept",buyer,new{proofKey}),Read(HttpMethod.Post,path+"/accept",buyer,new{proofKey}));
                var count=await db.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM dbo.SalesDeliveryItem d JOIN dbo.SalesDelivery s ON s.Id=d.SalesDeliveryId
                    JOIN dbo.OccasionOrderLine l ON l.OrderItemId=d.ShopOrderItemId WHERE l.LineKey=@line AND s.Status=1
                    """,new{line});
                Assert.AreEqual(1,count);
                return proofKey;
            }
        }

        static string Quote(Guid key)=>$"{root}/commerce/occasion-quotes/{key}";
        Task SaveAsync(string path,object evidence)=>
            File.WriteAllTextAsync(path,JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}),Ct);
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
    private sealed record MaintenancePlan(Guid QuoteKey,DateTimeOffset Period,DateTimeOffset Due,MaintenanceVisit[] Visits);
    private sealed record MaintenanceVisit(Guid LineKey,DateTimeOffset StartsAt);
    private sealed record MaintenanceAllocation(Guid LineKey,decimal Amount);
}
