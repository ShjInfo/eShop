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
    public Task StoreInspectionS23PricesEachPointAndRefundsTheMissedPoint()=>VerifyTradeAsync("S23",0);

    [TestMethod]
    public Task S23ListingTrialChecksOutAndVerifiesInspectionPhotosOnThreePlatforms()=>VerifyTradeAsync("S23",0,listingTrial:true);

    private async Task VerifyStoreInspectionAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,CleaningTestClock clock,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool listingTrial)
    {
        const string root="/api/hosted-shops/1";
        const string listing=root+"/api/listing-templates";
        const string offers=root+"/api/occasion/quotes";
        const decimal price=60m;
        const decimal total=120m;
        var buyer=actors["customer"].Person;
        var outsider=actors["other"].Person;
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var template=(await Read(HttpMethod.Get,listing,Owner)).Deserialize<ListingEditTemplate[]>(json)!.Single(t=>t.Code=="S23");
        var fields=template.Fields.Where(f=>f.Required).ToDictionary(f=>f.Key,Sample);
        fields["scope"]="隔离门店，检查 A01 入口灯箱通电和外观、A02 收银展示架稳固和陈列";
        fields["schedule"]="同日分两个时段核对现场";
        fields["points"]="2";
        fields["point_fee"]="60";
        fields["delivery"]="每个点位提交一张照片及独立巡检报告，客户逐点核对";
        var draftKey=Guid.NewGuid();
        var draft=await Read(HttpMethod.Put,$"{listing}/drafts/{draftKey:D}",Owner,
            new SaveListingEditDraft("S23",template.Version,template.Example,fields,0));
        Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength());
        settings["LocalCommerce:SampleServiceShopId"]="1";
        settings["LocalCommerce:SampleServiceDrafts:S23"]=draftKey.ToString("D");

        var directory=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        var anchor=DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        if(listingTrial)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(directory));
            var plans=new Dictionary<string,InspectionPlan>
            {
                ["web"]=await QuoteAsync(anchor.AddHours(1),checkPricing:true),
                ["windows"]=await QuoteAsync(anchor.AddHours(4),checkPricing:false),
                ["android"]=await QuoteAsync(anchor.AddHours(7),checkPricing:false)
            };
            await PlaceOrdersAsync(directory!,plans);
            foreach(var (platform,plan) in plans)
            {
                var path=platform=="web"?Path.Combine(directory!,"web","order.json"):Path.Combine(directory!,platform,"S23","order.json");
                var placed=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path,Ct));
                Assert.AreEqual(draftKey,placed.GetProperty("draftKey").GetGuid());
                Assert.AreEqual(total,placed.GetProperty("total").GetDecimal());
                var orderKey=placed.GetProperty("orderKey").GetGuid();
                var evidence=await ProcessAsync(plan,orderKey,platform=="android",directory!,platform);
                await SaveAsync(Path.Combine(directory!,platform+"-processing.json"),evidence);
            }
        }
        else
        {
            var plan=await QuoteAsync(anchor.AddHours(1),checkPricing:true);
            var orderKey=Guid.NewGuid();
            var quote=Quote(plan.QuoteKey);
            var checkout=new{requestId=orderKey,expectedTotal=total};
            await Expect(HttpMethod.Post,quote+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
            await Read(HttpMethod.Post,quote+"/approve",buyer,new{expectedTotal=total});
            await Read(HttpMethod.Post,quote+"/checkout",buyer,checkout);
            var evidence=await ProcessAsync(plan,orderKey,true,directory,"backend");
            if(!string.IsNullOrWhiteSpace(directory)) await SaveAsync(Path.Combine(directory,"S23-transaction.json"),evidence);
        }

        async Task<InspectionPlan> QuoteAsync(DateTimeOffset startsAt,bool checkPricing)
        {
            var first=new InspectionPoint(Guid.NewGuid(),"A01","入口灯箱",startsAt);
            var second=new InspectionPoint(Guid.NewGuid(),"A02","收银展示架",startsAt.AddMinutes(40));
            var quoteKey=Guid.NewGuid();
            var due=second.StartsAt.AddHours(1);
            var lines=new[]{first,second}.Select(point=>new{lineKey=point.Key,kind="InspectionPoint",
                terms=$"{point.Code} {point.Label}",worker=Owner,startsAt=point.StartsAt,endsAt=point.StartsAt.AddMinutes(30),
                units=1,unitPrice=price}).ToArray();
            var offer=new{quoteKey,category="S23",buyer,title="门店巡检",location="隔离测试门店",dueAt=due,lines,draftKey};
            if(checkPricing)
            {
                await Expect(HttpMethod.Post,offers,Owner,HttpStatusCode.NotFound,offer with{draftKey=Guid.NewGuid()});
                await Expect(HttpMethod.Post,offers,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{lines[0]}});
                await Expect(HttpMethod.Post,offers,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{lines[0],lines[1] with{unitPrice=61m}}});
                await Expect(HttpMethod.Post,offers,Owner,HttpStatusCode.Conflict,offer with{lines=new[]{lines[0],lines[1] with{terms="ａ０１ 入口灯箱"}}});
            }
            var quoted=await Read(HttpMethod.Post,offers,Owner,offer);
            Assert.AreEqual(total,quoted.GetProperty("total").GetDecimal());
            Assert.HasCount(2,quoted.GetProperty("lines").EnumerateArray().ToArray());
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",outsider,HttpStatusCode.NotFound,new{expectedTotal=total});
            await Expect(HttpMethod.Post,Quote(quoteKey)+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=total-0.01m});
            return new(quoteKey,first,second,due);
        }

        async Task PlaceOrdersAsync(string output,Dictionary<string,InspectionPlan> plans)
        {
            var galleryPath=$"{listing}/galleries/draft/{draftKey:D}";
            var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(json)!;
            var image=gallery.Samples.Single().ImageKey;
            gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{image:D}?revision={gallery.Revision}",Owner)).Deserialize<ListingGallery>(json)!;
            await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,gallery.Images.Select(item=>item.ImageKey).ToArray(),image));
            using var picture=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{image:D}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,picture.StatusCode);
            var cover=Digest(await picture.Content.ReadAsByteArrayAsync(Ct));
            var revision=draft.GetProperty("revision").GetInt64();
            await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
            {
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code="S23",draftKey,quote=plans["web"].QuoteKey,revision,total,cover,quantity=1})
            },listingWorkspace:true);
            await SaveAsync(Path.Combine(output,"web-receipts.json"),new[]{new{code="S23",draftKey,templateVersion=template.Version,
                second=image,trial=new{windows=plans["windows"].QuoteKey,android=plans["android"].QuoteKey}}});
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
        }

        async Task<object> ProcessAsync(InspectionPlan plan,Guid orderKey,bool missed,string? output,string platform)
        {
            var orderPath=$"{root}/commerce/occasion-orders/{orderKey:D}";
            var sellerPath=$"{root}/api/occasion/orders/{orderKey:D}/lines";
            var reviewPath=$"{root}/api/occasion-review/{orderKey:D}";
            var quote=await Read(HttpMethod.Get,Quote(plan.QuoteKey),buyer);
            Assert.AreEqual(JsonValueKind.String,quote.GetProperty("approvedAt").ValueKind);
            var firstBytes=await PhotoAsync(plan.First.Code);
            var secondBytes=await PhotoAsync(plan.Second.Code);
            Assert.AreNotEqual(Digest(firstBytes),Digest(secondBytes));
            var firstInput=new InspectionPhotoRequest(Guid.NewGuid(),"image/png",firstBytes);
            await Expect(HttpMethod.Post,LinePath(plan.First)+"/inspection-photo",Owner,HttpStatusCode.Conflict,firstInput);
            var pending=await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer);
            await pay(pending,orderKey);
            Assert.AreEqual(plan.QuoteKey,(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("quoteKey").GetGuid());
            var allocations=(await db.QueryAsync<InspectionAllocation>("""
                SELECT l.LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrder o JOIN dbo.OccasionOrderLine l ON l.OrderId=o.Id
                JOIN dbo.ShopOrderItem i ON i.Id=l.OrderItemId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey})).ToDictionary(x=>x.LineKey,x=>x.Amount);
            Assert.AreEqual(price,allocations[plan.First.Key]);
            Assert.AreEqual(price,allocations[plan.Second.Key]);
            var first=await CompletePointAsync(plan.First,firstInput,null);
            var paymentKey=await db.QuerySingleAsync<Guid>("""
                SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                """,new{orderKey});
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            if(!missed)
            {
                var second=await CompletePointAsync(plan.Second,new(Guid.NewGuid(),"image/png",secondBytes),first.PhotoKey);
                var settled=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
                Assert.AreEqual(total,settled.GetProperty("recognizedAmount").GetDecimal());
                Assert.AreEqual(0m,settled.GetProperty("approvedRefund").GetDecimal());
                await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,0m);
                return new{draftKey,plan.QuoteKey,orderKey,paymentKey,paid=total,allocations,first,second,retained=total,refunded=0m};
            }

            var reviewPhoto=$"{reviewPath}/lines/{plan.First.Key:D}/inspection-photo/{first.PhotoKey:D}";
            await Expect(HttpMethod.Get,reviewPhoto,Admin,HttpStatusCode.NotFound);
            clock.Set(plan.DueAt.AddSeconds(1));
            var disputePath=$"{root}/commerce/orders/{orderKey:D}/dispute";
            var dispute=await Read(HttpMethod.Post,disputePath,buyer,new{reason="已验收入口灯箱，收银展示架漏检。"});
            var held=await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey});
            Assert.AreEqual(allocations[plan.Second.Key],held);
            await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,0m);
            await CheckDownloadAsync(reviewPhoto,Admin,firstBytes);
            await Expect(HttpMethod.Get,LinePath(plan.Second)+"/proof",buyer,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,LinePath(plan.Second)+"/inspection-photo",Owner,HttpStatusCode.Conflict,
                new InspectionPhotoRequest(Guid.NewGuid(),"image/png",secondBytes));
            await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
            var buyerEvidence=Guid.NewGuid();
            var merchantEvidence=Guid.NewGuid();
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=buyerEvidence,statement="入口灯箱照片及报告已验收，收银展示架没有巡检。"});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey:D}/evidence",Owner,
                new{requestId=merchantEvidence,statement="核实第二点位没有照片和报告。"});
            var review=reviewPath+"/resolve";
            var decision=new{retain=new[]{plan.First.Key},reason="保留已验收的入口灯箱，漏检点位按成交分摊原路退款。",
                checkedTransfers=new[]{first.PhotoKey}};
            await Expect(HttpMethod.Post,review,Owner,HttpStatusCode.Forbidden,decision);
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{checkedTransfers=[]});
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{checkedTransfers=[Guid.NewGuid()]});
            await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,decision with{retain=new[]{plan.First.Key,plan.Second.Key}});
            var resolved=await Read(HttpMethod.Post,review,Admin,decision);
            Assert.AreEqual(allocations[plan.First.Key],resolved.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(held,resolved.GetProperty("approvedRefund").GetDecimal());
            var refundKey=resolved.GetProperty("refundKey").GetGuid();
            await wait(async()=>await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE RefundKey=@refundKey AND AppliedAt IS NOT NULL)",new{refundKey}));
            Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,decision)).GetProperty("refundKey").GetGuid());
            var refunds=(await db.QueryAsync<decimal>("""
                SELECT r.Amount FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                """,new{orderKey})).ToArray();
            CollectionAssert.AreEqual(new[]{held},refunds);
            await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,held);
            var close=$"{root}/api/order-dispute-review/{orderKey:D}/refund";
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,close,Admin,new{refundKey})).GetProperty("state").GetString());
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,close,Admin,new{refundKey})).GetProperty("state").GetString());
            return new{draftKey,plan.QuoteKey,orderKey,paymentKey,paid=total,allocations,first,missedPoint=plan.Second,
                dispute=dispute.GetProperty("id").GetGuid(),buyerEvidence,merchantEvidence,frozen=held,
                refundKey,refundCount=refunds.Length,retained=allocations[plan.First.Key],refunded=refunds.Single()};

            async Task<InspectionEvidence> CompletePointAsync(InspectionPoint point,InspectionPhotoRequest photo,Guid? wrongPhoto)
            {
                clock.Set(point.StartsAt.AddMinutes(3));
                var readLine=LinePath(point);
                var seller=$"{sellerPath}/{point.Key:D}";
                var upload=readLine+"/inspection-photo";
                await Expect(HttpMethod.Post,upload,Owner,HttpStatusCode.Conflict,photo);
                var handoff=new{key=Guid.NewGuid(),label=$"{orderKey:N}-{point.Code}",note=$"双方核对点位 {point.Label}"};
                await Read(HttpMethod.Post,seller+"/handoff",Owner,handoff);
                await Read(HttpMethod.Post,$"{readLine}/handoff/{handoff.key:D}/confirm",buyer);
                var work=new{key=Guid.NewGuid(),note=$"完成{point.Label}约定检查，现场图像另附。"};
                await Read(HttpMethod.Post,seller+"/work",Owner,work);
                var report=new{proofKey=Guid.NewGuid(),unitsDelivered=1,evidence=$"{point.Label}已检查，外观及约定项目通过。",
                    inspectionPhotoKey=(Guid?)null};
                await Expect(HttpMethod.Post,readLine+"/proof",Owner,HttpStatusCode.Conflict,report);
                if(wrongPhoto.HasValue)
                    await Expect(HttpMethod.Post,readLine+"/proof",Owner,HttpStatusCode.Conflict,report with{inspectionPhotoKey=wrongPhoto});
                await Expect(HttpMethod.Post,upload,outsider,HttpStatusCode.NotFound,photo);
                await Expect(HttpMethod.Post,upload,Owner,HttpStatusCode.BadRequest,photo with{MediaType="image/jpeg"});
                var uploaded=await Read(HttpMethod.Post,upload,Owner,photo);
                var digest=Digest(photo.Content);
                Assert.AreEqual(digest,uploaded.GetProperty("digest").GetString());
                Assert.AreEqual(photo.PhotoKey,uploaded.GetProperty("photoKey").GetGuid());
                Assert.AreEqual(photo.PhotoKey,(await Read(HttpMethod.Post,upload,Owner,photo)).GetProperty("photoKey").GetGuid());
                await Expect(HttpMethod.Post,upload,Owner,HttpStatusCode.Conflict,photo with{PhotoKey=Guid.NewGuid()});
                await Read(HttpMethod.Post,readLine+"/proof",Owner,report with{inspectionPhotoKey=(Guid?)photo.PhotoKey});
                var proof=await Read(HttpMethod.Get,readLine+"/proof",buyer);
                Assert.AreEqual(photo.PhotoKey,proof.GetProperty("inspectionPhotoKey").GetGuid());
                var filePath=upload+"/"+photo.PhotoKey.ToString("D");
                await Expect(HttpMethod.Get,filePath,outsider,HttpStatusCode.NotFound);
                var otherPoint=point==plan.First?plan.Second:plan.First;
                await Expect(HttpMethod.Get,$"{LinePath(otherPoint)}/inspection-photo/{photo.PhotoKey:D}",buyer,HttpStatusCode.NotFound);
                await CheckDownloadAsync(filePath,buyer,photo.Content);
                var cipher=await db.ExecuteScalarAsync<byte[]>("SELECT ProtectedContent FROM dbo.OccasionInspectionPhoto WHERE PhotoKey=@PhotoKey",new{photo.PhotoKey});
                Assert.IsFalse(photo.Content.AsSpan().SequenceEqual(cipher!));
                await Expect(HttpMethod.Post,readLine+"/accept",Owner,HttpStatusCode.NotFound,new{report.proofKey});
                await Read(HttpMethod.Post,readLine+"/accept",buyer,new{report.proofKey});
                await Read(HttpMethod.Post,readLine+"/accept",buyer,new{report.proofKey});
                if(!string.IsNullOrWhiteSpace(output))
                {
                    Directory.CreateDirectory(output);
                    await File.WriteAllBytesAsync(Path.Combine(output,$"{platform}-{point.Code}-photo.png"),photo.Content,Ct);
                }
                return new(point.Key,point.Code,photo.PhotoKey,digest,handoff.key,work.key,report.proofKey,report.evidence);
            }

            string LinePath(InspectionPoint point)=>$"{orderPath}/lines/{point.Key:D}";
        }

        async Task CheckDownloadAsync(string path,Guid actor,byte[] expected)
        {
            using var response=await SendAsync(api,HttpMethod.Get,path,actor);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,path);
            Assert.IsTrue(response.Headers.CacheControl?.NoStore==true);
            Assert.AreEqual("image/png",response.Content.Headers.ContentType?.MediaType);
            CollectionAssert.AreEqual(expected,await response.Content.ReadAsByteArrayAsync(Ct));
        }
        static string Quote(Guid key)=>$"/api/hosted-shops/1/commerce/occasion-quotes/{key:D}";
        static string Digest(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
        async Task<byte[]> PhotoAsync(string point)
        {
            await using var resource=typeof(ShopOperationsRouteTests).Assembly.GetManifestResourceStream($"InspectionFixtures.{point}.png")!;
            using var file=new MemoryStream();
            await resource.CopyToAsync(file,Ct);
            return file.ToArray();
        }
        Task SaveAsync(string path,object evidence)=>
            File.WriteAllTextAsync(path,JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}),Ct);
        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{method} {path}: "+await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? input=null)
        {
            using var response=await SendAsync(api,method,path,actor,input);
            Assert.AreEqual(status,response.StatusCode,$"{method} {path}: "+await response.Content.ReadAsStringAsync(Ct));
        }
    }

    private sealed record InspectionPlan(Guid QuoteKey,InspectionPoint First,InspectionPoint Second,DateTimeOffset DueAt);
    private sealed record InspectionPoint(Guid Key,string Code,string Label,DateTimeOffset StartsAt);
    private sealed record InspectionPhotoRequest(Guid PhotoKey,string MediaType,byte[] Content);
    private sealed record InspectionAllocation(Guid LineKey,decimal Amount);
    private sealed record InspectionEvidence(Guid LineKey,string Point,Guid PhotoKey,string Digest,Guid HandoffKey,Guid WorkKey,Guid ProofKey,string Report);
}
