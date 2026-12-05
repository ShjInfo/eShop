using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task TranscriptS22PricesMeasuredAudioAndRefundsTheUnacceptedBatch()=>VerifyTradeAsync("S22",0);

    [TestMethod]
    public Task S22ListingTrialChecksOutAndVerifiesTranscriptBatchesOnThreePlatforms()=>VerifyTradeAsync("S22",0,listingTrial:true);

    [TestMethod]
    public Task TranscriptS22AfterSaleOnThreePlatforms()=>VerifyTradeAsync("S22",0,fulfillmentUi:true,afterSaleScreens:true);

    [TestMethod]
    public Task TranscriptS22MeasuresSecondsRefundsLockedShareAndPurgesExpiredSource()=>
        VerifyTradeAsync("S22",0,transcriptSpecialty:true);

    [TestMethod]
    public Task TranscriptS22UploadAndPayOnThreePlatforms() =>
        VerifyTradeAsync("S22",0,fulfillmentUi:true,afterSaleScreens:true,transcriptSpecialty:true,transcriptClients:true);

    private async Task VerifyDocumentServiceOrdersAsync(string category,HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,
        Random random,CleaningTestClock clock,Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,
        Dictionary<string,RepairBrowserActor>? actors=null,string? afterSaleClockKey=null,bool transcriptSpecialty=false,bool transcriptClients=false)
    {
        const string root="/api/hosted-shops/1";
        const string templates=root+"/api/listing-templates";
        var buyer=actors?["customer"].Person??Guid.NewGuid();
        var defaultWorker=Guid.NewGuid();
        var outsider=actors?["other"].Person??Guid.NewGuid();
        var legal=category=="S08";
        var translation=category=="S09";
        var transcript=category=="S22";
        Guid? draftKey=null;
        int templateVersion=0;
        long revision=0;
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        var listingTrial=actors is not null && afterSaleClockKey is null && !transcriptSpecialty;
        var plans=new Dictionary<string,(Guid Quote,Func<Task> Finish)>();
        var assignedSources=new List<(Guid Worker,string Path)>();
        if(transcript)
        {
            var template=(await Read(HttpMethod.Get,templates,Owner)).Deserialize<ListingEditTemplate[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!
                .Single(t=>t.Code==category);
            var fields=new Dictionary<string,string>{["description"]="按录音分钟计价的分批书面转写",["access"]="仅受托人限时读取合成录音",["billing"]="音频分钟",["quantity"]="3",
                ["unit_fee"]="12.50",["batches"]="2",["delivery"]="分两批提交书面转写",["acceptance"]="抽查时间点及文本，按最新版本确认"};
            draftKey=Guid.NewGuid();
            var draft=await Read(HttpMethod.Put,$"{templates}/drafts/{draftKey}",Owner,new SaveListingEditDraft(category,template.Version,template.Example,fields,0));
            templateVersion=template.Version;
            revision=draft.GetProperty("revision").GetInt64();
            Assert.AreEqual(0,draft.GetProperty("missingFields").GetArrayLength(),draft.GetProperty("missingFields").ToString());
            settings["LocalCommerce:SampleServiceShopId"]="1";
            settings[$"LocalCommerce:SampleServiceDrafts:{category}"]=draftKey.Value.ToString("D");
        }
        if(afterSaleClockKey is not null)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            var now=clock.GetUtcNow();
            var chosen=Environment.GetEnvironmentVariable("ESHOP_TEST_S22_ACCEPTANCE_PLATFORM");
            foreach(var platform in new[]{"web","windows","android"}.Where(platform=>chosen is null || !transcriptClients || platform==chosen))
            {
                clock.Set(now);
                await Verify(platform,partial:true,12.50m,transcriptClients?21.87m:25m);
            }
            return;
        }
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@defaultWorker,'Viewer')",new{defaultWorker});
        if(listingTrial)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(artifacts));
            Assert.IsNotNull(actors);
            await Verify("web",partial:false,12.50m,25m);
            await Verify("windows",partial:false,12.50m,25m);
            await Verify("android",partial:true,12.50m,25m);
            var galleryPath=$"{templates}/galleries/draft/{draftKey:D}";
            var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var gallery=(await Read(HttpMethod.Get,galleryPath,Owner)).Deserialize<ListingGallery>(json)!;
            var image=gallery.Samples.Single().ImageKey;
            gallery=(await Read(HttpMethod.Post,$"{galleryPath}/samples/{image:D}?revision={gallery.Revision}",Owner)).Deserialize<ListingGallery>(json)!;
            await Read(HttpMethod.Put,galleryPath,Owner,new SaveListingGallery(gallery.Revision,gallery.Images.Select(item=>item.ImageKey).ToArray(),image));
            using var picture=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/{image:D}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,picture.StatusCode);
            var cover=Convert.ToHexStringLower(SHA256.HashData(await picture.Content.ReadAsByteArrayAsync(Ct)));
            await RunCommerceBrowserAsync(api,actors,"listing-trial-checkout-live.cjs",new()
            {
                ["LISTING_TRIAL_CASE"]=JsonSerializer.Serialize(new{code="S22",draftKey,quote=plans["web"].Quote,revision,total=37.50m,cover,quantity=1})
            },listingWorkspace:true);
            await File.WriteAllTextAsync(Path.Combine(artifacts!,"web-receipts.json"),JsonSerializer.Serialize(new[]{new{code="S22",draftKey,
                templateVersion,second=image,trial=new{windows=plans["windows"].Quote,android=plans["android"].Quote}}}),Ct);
            await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
            foreach(var plan in plans.Values) await plan.Finish();
            return;
        }
        if(legal)
        {
            var admission=new{worker=defaultWorker,evidenceReference="隔离夹具合同审阅准入",approvedUntil=clock.GetUtcNow().AddDays(3),active=true};
            var sample=new{requestKey=Guid.NewGuid(),category,worker=defaultWorker,scope="未核验人员试单",accessUntil=clock.GetUtcNow().AddHours(2),
                source=new{format="text/plain",text="隔离测试合同书面材料"}};
            await Expect(HttpMethod.Post,root+"/commerce/document-requests",buyer,HttpStatusCode.Conflict,sample);
            await Expect(HttpMethod.Post,root+"/api/document-providers",Owner,HttpStatusCode.Forbidden,admission);
            await Read(HttpMethod.Post,root+"/api/document-providers",Admin,admission);
            await Verify("fixed",partial:true,primaryPrice:200m,secondaryPrice:400m);
        }

        if(category=="S10")
        {
            var expires=clock.GetUtcNow().AddMinutes(2);
            var temporary=new{requestKey=Guid.NewGuid(),category,worker=defaultWorker,scope="限时整理档案授权",accessUntil=expires,
                source=new{format="text/plain",text="原材料仅在短时授权内可见"}};
            await Read(HttpMethod.Post,root+"/commerce/document-requests",buyer,temporary);
            var temporarySource=$"{root}/commerce/document-requests/{temporary.requestKey}/source";
            await Read(HttpMethod.Get,temporarySource,defaultWorker);
            clock.Set(expires.AddSeconds(1));
            await Expect(HttpMethod.Get,temporarySource,defaultWorker,HttpStatusCode.NotFound);
            await Read(HttpMethod.Get,temporarySource,buyer);
        }
        if(transcriptSpecialty)
        {
            await Verify("seconds-expiry",partial:true,12.50m,21.87m);
            return;
        }
        await Verify(transcript?"audio-partial":"random",partial:true,primaryPrice:transcript?12.50m:translation?RandomPrice(random,67,221):RandomPrice(random,13500,26950),
            secondaryPrice:transcript?25m:RandomPrice(random,28200,48650));
        if(!legal) await Verify("full",partial:false,primaryPrice:transcript?12.50m:RandomPrice(random,3900,12000),
            secondaryPrice:transcript?25m:RandomPrice(random,5100,9885));

        async Task Verify(string variant,bool partial,decimal primaryPrice,decimal secondaryPrice)
        {
            var now=clock.GetUtcNow();
            var deadline=DateTimeOffset.FromUnixTimeMilliseconds(now.AddMinutes(random.Next(43,138)).ToUnixTimeMilliseconds());
            var worker=afterSaleClockKey is null?defaultWorker:Guid.NewGuid();
            if(afterSaleClockKey is not null)
                await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@worker,'Viewer')",new{worker});
            var requestKey=Guid.NewGuid();
            var firstKey=Guid.NewGuid();
            var quoteKey=Guid.NewGuid();
            var orderKey=Guid.NewGuid();
            var bodyText=transcript?transcriptSpecialty?SyntheticTranscriptAudio(2,5):SyntheticTranscriptAudio(3):translation?string.Join(" ",Enumerable.Repeat("Cedar invoice contains five entries.",random.Next(2,7)))
                : $"隔离原始资料私有标识 {Guid.NewGuid():N}";
            var byCharacter=translation && partial;
            var units=byCharacter?bodyText.Count(char.IsLetterOrDigit):1;
            var earned=transcriptSpecialty?4.17m:units*primaryPrice;
            var total=earned+secondaryPrice;
            var request=new{requestKey,category,worker,scope=transcript?"按已确认时长分批转写合成录音":legal?"审阅模拟合同":translation?"翻译模拟交易说明":"整理模拟业务资料",accessUntil=deadline.AddMinutes(25),
                draftKey,source=new{format=transcript?"audio/wav":"text/plain",text=bodyText}};
            var requestPath=$"{root}/commerce/document-requests/{requestKey}";
            if(transcript && partial)
            {
                await Expect(HttpMethod.Post,root+"/commerce/document-requests",buyer,HttpStatusCode.NotFound,request with{draftKey=Guid.NewGuid()});
                await Expect(HttpMethod.Post,root+"/commerce/document-requests",buyer,HttpStatusCode.BadRequest,request with{source=request.source with{text="not audio"}});
                await Expect(HttpMethod.Post,root+"/commerce/document-requests",buyer,HttpStatusCode.Conflict,request with{source=request.source with{text=SyntheticTranscriptAudio(2)}});
            }
            var blockedFormats=new Dictionary<string,int>();
            Guid? fractionalRequest=null;
            if(transcriptSpecialty)
            {
                foreach(var (format,signature) in new[]{("audio/mpeg","ID3"),("audio/mp4","ftypM4A"),("audio/flac","fLaC")})
                {
                    using var blocked=await SendAsync(api,HttpMethod.Post,root+"/commerce/document-requests",buyer,
                        request with{source=new{format,text=Convert.ToBase64String(Encoding.ASCII.GetBytes(signature))}});
                    Assert.AreEqual(HttpStatusCode.BadRequest,blocked.StatusCode);
                    blockedFormats[format]=(int)blocked.StatusCode;
                }
                var incompatible=Convert.FromBase64String(bodyText);
                incompatible[34]=16;
                await Expect(HttpMethod.Post,root+"/commerce/document-requests",buyer,HttpStatusCode.BadRequest,
                    request with{source=request.source with{text=Convert.ToBase64String(incompatible)}});
                var empty=await db.ExecuteScalarAsync<bool>(
                    "SELECT NOT EXISTS(SELECT 1 FROM dbo.DocumentServiceRequest WHERE RequestKey=@requestKey)",new{requestKey});
                Assert.IsTrue(empty);
                fractionalRequest=Guid.NewGuid();
                var fractional=await Read(HttpMethod.Post,root+"/commerce/document-requests",buyer,request with
                {
                    requestKey=fractionalRequest.Value,accessUntil=transcriptClients?now.AddHours(25):request.accessUntil.AddMinutes(1),
                    source=request.source with{text=SyntheticTranscriptAudio(2,5,trimSamples:4000)}
                });
                Assert.AreEqual(125,fractional.GetProperty("audioSeconds").GetInt32());
                Assert.AreEqual(JsonValueKind.Null,fractional.GetProperty("audioMinutes").ValueKind);
            }
            Task? clientFlow=null;
            var paidSignal=now.AddSeconds(1);
            var intakePath=TranscriptIntake.Path(1,draftKey.GetValueOrDefault());
            JsonElement source;
            if(transcriptClients)
            {
                settings["LocalCommerce:TranscriptAssignee"]=worker.ToString("D");
                var marker=$"三端 S22 录音 {Guid.NewGuid():N}";
                var output=Path.Combine(artifacts!,variant,"recording-and-refund");
                clientFlow=RunTimedFulfillmentScreensAsync(api,actors!,category,variant,requestKey,output,new
                {
                    transcriptPurchase=true,clockKey=afterSaleClockKey,draftKey,scope=marker,paidSignal,gateway=gateway.AbsoluteUri
                });
                await WaitForClientAsync(async()=>
                {
                    requestKey=await db.ExecuteScalarAsync<Guid>("""
                        SELECT RequestKey FROM dbo.DocumentServiceRequest WHERE Buyer=@buyer AND DraftKey=@draftKey
                            AND starts_with(Scope,@marker)
                        """,new{buyer,draftKey,marker});
                    return requestKey!=Guid.Empty;
                });
                requestPath=$"{root}/commerce/document-requests/{requestKey:D}";
                var intake=await Read(HttpMethod.Get,$"{intakePath}/{requestKey:D}",buyer);
                request=request with{requestKey=requestKey,accessUntil=intake.GetProperty("accessUntil").GetDateTimeOffset()};
                Assert.AreEqual(125,intake.GetProperty("audioSeconds").GetInt32());
                await Expect(HttpMethod.Get,$"{intakePath}/{requestKey:D}",outsider,HttpStatusCode.NotFound);
                var material=await Read(HttpMethod.Get,requestPath+"/source",buyer);
                source=JsonSerializer.SerializeToElement(new{audioSeconds=125,sourceKey=material.GetProperty("key").GetGuid(),
                    sourceDigest=material.GetProperty("digest").GetString(),audioMinutes=(int?)null});
            }
            else source=await Read(HttpMethod.Post,root+"/commerce/document-requests",buyer,request);
            if(byCharacter) Assert.AreEqual(units,source.GetProperty("characterCount").GetInt32());
            if(transcript)
            {
                Assert.AreEqual(transcriptSpecialty?125:180,source.GetProperty("audioSeconds").GetInt32());
                if(transcriptSpecialty) Assert.AreEqual(JsonValueKind.Null,source.GetProperty("audioMinutes").ValueKind);
                else Assert.AreEqual(3,source.GetProperty("audioMinutes").GetInt32());
            }
            var sourceKey=source.GetProperty("sourceKey").GetGuid();
            var sourceDigest=source.GetProperty("sourceDigest").GetString();
            var materialPath=requestPath+"/source";
            using(var response=await SendAsync(api,HttpMethod.Get,materialPath,worker,null))
            {
                Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
                Assert.IsTrue(response.Headers.CacheControl?.NoStore==true);
                var material=await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
                Assert.AreEqual(sourceKey,material.GetProperty("key").GetGuid());
                Assert.AreEqual(bodyText,material.GetProperty("text").GetString());
                Assert.AreEqual(sourceDigest,material.GetProperty("digest").GetString());
            }
            foreach(var actor in new[]{Owner,Admin,outsider})
                await ExpectPrivateReadDenied(materialPath,actor);
            if(afterSaleClockKey is not null)
            {
                await ExpectPrivateReadDenied(materialPath,actors!["reviewer"].Person);
                Assert.AreEqual(sourceDigest,(await Read(HttpMethod.Get,materialPath,buyer)).GetProperty("digest").GetString());
                foreach(var previous in assignedSources)
                {
                    await ExpectPrivateReadDenied(materialPath,previous.Worker);
                    await ExpectPrivateReadDenied(previous.Path,worker);
                }
                assignedSources.Add((worker,materialPath));
                clock.Set(request.accessUntil.AddSeconds(1));
                await Expect(HttpMethod.Get,materialPath,worker,HttpStatusCode.NotFound);
                clock.Set(now);
                Assert.AreEqual(sourceDigest,(await Read(HttpMethod.Get,materialPath,worker)).GetProperty("digest").GetString());
            }
            var cipher=await db.QuerySingleAsync<byte[]>("SELECT SourceData FROM dbo.DocumentServiceRequest WHERE RequestKey=@requestKey",
                new{requestKey});
            Assert.IsFalse(Encoding.UTF8.GetString(cipher).Contains(bodyText,StringComparison.Ordinal));

            var firstKind=transcript?"Transcript1":legal?"RiskChecklist":translation?"Translation":"MaterialIndex";
            var lastKind=transcript?"Transcript2":legal?"WrittenOpinion":translation?"Glossary":"OrganizationSummary";
            var pricing=transcript?(transcriptSpecialty?"BySecond":"ByMinute"):byCharacter?"ByCharacter":"Fixed";
            var lines=new[]{
                new{kind=firstKind,terms=transcript?(transcriptSpecialty?"第一批 00:00–00:20，提交带时间点的转写稿":"第一批 00:00–01:00，提交带时间点的转写稿"):legal?"逐条列出模拟合同风险":translation?"提交完整中文书面译稿":"提交带档案编号的归档目录",
                    pricing,unitPrice=primaryPrice,revisionLimit=translation || transcript?1:0,units=transcript?(transcriptSpecialty?20:(int?)1):null},
                new{kind=lastKind,terms=transcript?(transcriptSpecialty?"第二批 00:20–02:05，提交带时间点的转写稿":"第二批 01:00–03:00，提交带时间点的转写稿"):legal?"单独提交完整书面意见":translation?"单独提交对照术语表":"单独提交整理摘要",
                    pricing=transcript?pricing:"Fixed",unitPrice=transcript?primaryPrice:secondaryPrice,revisionLimit=0,units=transcript?(transcriptSpecialty?105:(int?)2):null}};
            var offer=new{quoteKey,dueAt=deadline,lines};
            if(transcript && partial)
            {
                await Expect(HttpMethod.Post,requestPath+"/quotes",worker,HttpStatusCode.BadRequest,offer with{lines=new[]{lines[0],lines[1] with{units=3}}});
                await Expect(HttpMethod.Post,requestPath+"/quotes",worker,HttpStatusCode.BadRequest,offer with{lines=new[]{lines[0],lines[1] with{unitPrice=13m}}});
            }
            if(partial && !transcript)
            {
                var old=offer with{quoteKey=firstKey,lines=new[]{lines[0],lines[1] with{unitPrice=secondaryPrice+1}}};
                await Read(HttpMethod.Post,requestPath+"/quotes",worker,old);
            }
            await Expect(HttpMethod.Post,requestPath+"/quotes",Owner,HttpStatusCode.NotFound,offer);
            var latest=await Read(HttpMethod.Post,requestPath+"/quotes",worker,offer);
            Assert.AreEqual(total,latest.GetProperty("total").GetDecimal());
            var quotedLines=latest.GetProperty("lines").EnumerateArray().ToArray();
            var retained=quotedLines.Single(line=>line.GetProperty("kind").GetString()==firstKind);
            var missing=quotedLines.Single(line=>line.GetProperty("kind").GetString()==lastKind);
            Assert.AreEqual(transcriptSpecialty?20:units,retained.GetProperty("units").GetInt32());
            if(transcriptSpecialty)
            {
                Assert.AreEqual(4.17m,retained.GetProperty("amount").GetDecimal());
                Assert.AreEqual(21.87m,missing.GetProperty("amount").GetDecimal());
                var offerPath=$"{root}/commerce/listing-trials/S22/{draftKey:D}?quoteKey={quoteKey:D}";
                var displayed=await Read(HttpMethod.Get,offerPath,buyer);
                Assert.AreEqual(26.04m,displayed.GetProperty("total").GetDecimal());
                var terms=displayed.GetProperty("terms").GetString()!;
                Assert.Contains("00:20（20 秒）",terms);
                Assert.Contains("01:45（105 秒）",terms);
                Assert.Contains("¥21.87",terms);
            }
            var keptKey=retained.GetProperty("lineKey").GetGuid();
            var otherKey=missing.GetProperty("lineKey").GetGuid();
            var quotePath=$"{root}/commerce/document-quotes/{quoteKey}";
            if(transcriptSpecialty)
                await Expect(HttpMethod.Post,requestPath+"/quotes",worker,HttpStatusCode.BadRequest,
                    offer with{quoteKey=Guid.NewGuid(),lines=new[]{lines[0] with{pricing="ByMinute",units=1},lines[1] with{pricing="ByMinute",units=2}}});
            await Expect(HttpMethod.Get,quotePath,Owner,HttpStatusCode.NotFound);
            var checkout=new{requestId=orderKey,expectedTotal=total};
            if(!transcriptClients) await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout);
            if(partial && !transcript) await Expect(HttpMethod.Post,$"{root}/commerce/document-quotes/{firstKey}/approve",buyer,
                HttpStatusCode.Conflict,new{expectedTotal=total+1});
            await Expect(HttpMethod.Post,quotePath+"/approve",worker,HttpStatusCode.NotFound,new{expectedTotal=total});
            await Expect(HttpMethod.Post,quotePath+"/approve",buyer,HttpStatusCode.Conflict,new{expectedTotal=total-0.01m});
            if(listingTrial)
            {
                var trial=$"{root}/commerce/listing-trials/{category}/{draftKey:D}?quoteKey={quoteKey:D}";
                await Expect(HttpMethod.Get,trial,outsider,HttpStatusCode.NotFound);
                var preview=await Read(HttpMethod.Get,trial,buyer);
                Assert.AreEqual(total,preview.GetProperty("total").GetDecimal());
                Assert.IsFalse(preview.GetRawText().Contains(sourceKey.ToString("D"),StringComparison.OrdinalIgnoreCase));
                plans[variant]=(quoteKey,FulfillAsync);
            }
            else await FulfillAsync();

            async Task WaitForClientAsync(Func<Task<bool>> condition)
            {
                var until=DateTimeOffset.UtcNow.AddMinutes(4);
                while(!await condition())
                {
                    if(clientFlow!.IsCompleted) await clientFlow;
                    Assert.IsTrue(!clientFlow.IsCompleted && DateTimeOffset.UtcNow<until,"等待客户端上传、报价确认或打开收银台超时。");
                    await Task.Delay(200,Ct);
                }
            }

            async Task FulfillAsync()
            {
                JsonElement ordered;
                JsonElement approved;
                if(listingTrial)
                {
                    var path=variant=="web"?Path.Combine(artifacts!,"web","order.json"):Path.Combine(artifacts!,variant,"S22","order.json");
                    var placed=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path,Ct));
                    Assert.AreEqual(draftKey,placed.GetProperty("draftKey").GetGuid());
                    Assert.AreEqual(total,placed.GetProperty("total").GetDecimal());
                    orderKey=placed.GetProperty("orderKey").GetGuid();
                    checkout=new{requestId=orderKey,expectedTotal=total};
                    approved=await Read(HttpMethod.Get,quotePath,buyer);
                    ordered=await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer);
                }
                else if(transcriptClients)
                {
                    await WaitForClientAsync(async()=>
                    {
                        orderKey=await db.ExecuteScalarAsync<Guid>("""
                            SELECT o.ShopOrderKey FROM dbo.DocumentServiceOrder d JOIN dbo.ShopOrder o ON o.Id=d.OrderId
                            WHERE d.QuoteKey=@quoteKey
                            """,new{quoteKey});
                        return orderKey!=Guid.Empty;
                    });
                    Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>(
                        "SELECT ConfirmedPaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey}));
                    await WaitForClientAsync(()=>Task.FromResult(clock.GetUtcNow()>=paidSignal));
                    checkout=new{requestId=orderKey,expectedTotal=total};
                    approved=await Read(HttpMethod.Get,quotePath,buyer);
                    ordered=await Read(HttpMethod.Post,$"{root}/commerce/payment/{orderKey:D}",buyer);
                }
                else
                {
                    approved=await Read(HttpMethod.Post,quotePath+"/approve",buyer,new{expectedTotal=total});
                    await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout with{expectedTotal=total+0.01m});
                    ordered=await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
                    Assert.HasCount(2,ordered.GetProperty("items").EnumerateArray().ToArray());
                }
                Assert.AreEqual(JsonValueKind.String,approved.GetProperty("approvedAt").ValueKind);
                await Expect(HttpMethod.Post,requestPath+"/quotes",worker,HttpStatusCode.Conflict,offer with{quoteKey=Guid.NewGuid()});
                await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
                await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout with{requestId=Guid.NewGuid()});
                var orderPath=$"{root}/commerce/document-orders/{orderKey}";
                var primary=$"{orderPath}/lines/{keptKey}";
                var secondary=$"{orderPath}/lines/{otherKey}";
                var firstDelivery=new{format="text/plain",text=transcript?(transcriptSpecialty?"00:00–00:20 合成录音第一批转写第一版。":"00:00–01:00 合成录音第一批转写第一版。"):legal?"风险清单书面件：第一条，核对合同签署方的权限。":translation?"隔离测试译稿第一版。":"归档目录：A01 模拟入库单。"};
                await Expect(HttpMethod.Post,primary+"/deliver",worker,HttpStatusCode.Conflict,firstDelivery);
                await pay(ordered,orderKey);
                Assert.AreEqual(quoteKey,(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("quoteKey").GetGuid());
                await Expect(HttpMethod.Delete,requestPath+"/access",worker,HttpStatusCode.NotFound);
                await Read(HttpMethod.Delete,requestPath+"/access",buyer);
                await Expect(HttpMethod.Get,materialPath,worker,HttpStatusCode.NotFound);
                await Read(HttpMethod.Get,materialPath,buyer);
                await Expect(HttpMethod.Post,primary+"/deliver",Owner,HttpStatusCode.NotFound,firstDelivery);
                var delivered=await Read(HttpMethod.Post,primary+"/deliver",worker,firstDelivery);
                var deliveryKey=delivered.GetProperty("deliveryKey").GetGuid();
                var acceptedDigest=delivered.GetProperty("digest").GetString();
                string? revisedKey=null;
                if(translation || transcript)
                {
                    var revision=new{deliveryKey,note=transcript?"请按第一批约定补齐时间点":"请按锁定版式补全第一节"};
                    await Read(HttpMethod.Post,primary+"/revise",buyer,revision);
                    var notePath=$"{primary}/deliveries/{deliveryKey}/revision";
                    await Expect(HttpMethod.Get,notePath,Owner,HttpStatusCode.NotFound);
                    Assert.AreEqual(revision.note,(await Read(HttpMethod.Get,notePath,worker)).GetProperty("text").GetString());
                    var encryptedNote=await db.QuerySingleAsync<byte[]>("SELECT NoteData FROM dbo.DocumentServiceRevisionRequest WHERE DeliveryKey=@deliveryKey",
                        new{deliveryKey});
                    Assert.IsFalse(Encoding.UTF8.GetString(encryptedNote).Contains(revision.note,StringComparison.Ordinal));
                    await Expect(HttpMethod.Post,$"{primary}/deliveries/{deliveryKey}/accept",buyer,HttpStatusCode.Conflict);
                    var revised=await Read(HttpMethod.Post,primary+"/deliver",worker,firstDelivery with{text=transcriptSpecialty?"00:00–00:20 第二版，已补齐时间点。":transcript?"00:00–01:00 第二版，已补齐时间点。":"隔离测试译稿第二版，已补全第一节。"});
                    var oldKey=deliveryKey;
                    deliveryKey=revised.GetProperty("deliveryKey").GetGuid();
                    acceptedDigest=revised.GetProperty("digest").GetString();
                    revisedKey=oldKey.ToString();
                    Assert.AreEqual(2,revised.GetProperty("version").GetInt32());
                    await Expect(HttpMethod.Post,primary+"/revise",buyer,HttpStatusCode.Conflict,revision with{deliveryKey=deliveryKey});
                    await Expect(HttpMethod.Post,$"{primary}/deliveries/{oldKey}/accept",buyer,HttpStatusCode.Conflict);
                }
                var deliveredPath=$"{primary}/deliveries/{deliveryKey}";
                await Expect(HttpMethod.Get,deliveredPath,Owner,HttpStatusCode.NotFound);
                await Expect(HttpMethod.Get,$"{secondary}/deliveries/{deliveryKey}",buyer,HttpStatusCode.NotFound);
                await Read(HttpMethod.Get,deliveredPath,buyer);
                await Expect(HttpMethod.Post,deliveredPath+"/accept",worker,HttpStatusCode.NotFound);
                await Read(HttpMethod.Post,deliveredPath+"/accept",buyer);
                if(transcript) await Read(HttpMethod.Post,deliveredPath+"/accept",buyer);
                await Expect(HttpMethod.Post,$"{secondary}/deliveries/{deliveryKey}/accept",buyer,HttpStatusCode.Conflict);

                var allocations=transcript?(await db.QueryAsync<TranscriptAllocation>("""
                    SELECT i.ProductKey AS LineKey,i.NetPaidAllocation AS Amount FROM dbo.ShopOrderItem i
                    JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                    """,new{orderKey})).ToDictionary(line=>line.LineKey,line=>line.Amount):null;
                if(allocations is not null)
                {
                    Assert.AreEqual(2,allocations.Count);
                    Assert.AreEqual(earned,allocations[keptKey]);
                    Assert.AreEqual(secondaryPrice,allocations[otherKey]);
                }

                if(!partial)
                {
                    var second=(await Read(HttpMethod.Post,secondary+"/deliver",worker,new{format="text/plain",text=transcript?"01:00–03:00 合成录音第二批转写。":translation?"术语书面对照表：发票，invoice。":"整理摘要：入库单 A01 已归档。"}))
                        .GetProperty("deliveryKey").GetGuid();
                    await Read(HttpMethod.Post,$"{secondary}/deliveries/{second}/accept",buyer);
                    var normal=await Read(HttpMethod.Post,orderPath+"/settle",buyer);
                    Assert.AreEqual(total,normal.GetProperty("earnedAmount").GetDecimal());
                    Assert.AreEqual(0m,normal.GetProperty("refundedAmount").GetDecimal());
                    var paymentKey=await db.QuerySingleAsync<Guid>("""
                        SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                        WHERE o.ShopOrderKey=@orderKey AND o.OrderStatus=6 AND o.PrepaidAmount=0
                        """,new{orderKey});
                    await VerifyGatewayRefundAsync(gateway,paymentKey,orderKey,0);
                    TestContext.WriteLine($"DOCUMENT_COMPLETE\t{category}\t{requestKey}\t{quoteKey}\t{orderKey}\t{paymentKey}\t{deliveryKey}\t{second}\t{total:F2}");
                    if(transcript) await SaveTranscriptEvidence(listingTrial?variant+"-processing":"S22-completed",new{draftKey,requestKey,sourceKey,sourceDigest,quoteKey,orderKey,paymentKey,
                        allocations,firstLine=keptKey,secondLine=otherKey,firstAccepted=deliveryKey,secondAccepted=second,paid=total,earned=total,refunded=0m});
                    return;
                }

                await Expect(HttpMethod.Post,orderPath+"/settle",buyer,HttpStatusCode.Conflict);
                await Expect(HttpMethod.Post,secondary+"/deliver",worker,HttpStatusCode.BadRequest,new{format="oral",text="电话口头说明已完成"});
                if(afterSaleClockKey is not null && !transcriptClients)
                {
                    var originalPayment=await db.QuerySingleAsync<Guid>("""
                        SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                        WHERE o.ShopOrderKey=@orderKey AND p.Status='Applied'
                        """,new{orderKey});
                    await VerifyGatewayRefundAsync(gateway,originalPayment,orderKey,0m);
                    var output=Path.Combine(artifacts!,variant,"after-sale");
                    var visits=new[]{new{key=keptKey,share=earned,accepted=true,minutes=1},new{key=otherKey,share=secondaryPrice,accepted=false,minutes=2}};
                    await RunTimedFulfillmentScreensAsync(api,actors!,category,variant,orderKey,output,new
                    {
                        afterSale=true,clockKey=afterSaleClockKey,due=deadline,afterDue=deadline.AddSeconds(1),line=keptKey,missing=otherKey,
                        visits,proofKey=deliveryKey,sourceKey,sourceRequest=requestKey,sourceDigest,
                        buyerToken=variant=="web"?actors!["customer"].Token:null,
                        reviewerToken=variant=="web"?null:actors!["reviewer"].Token
                    });
                    var salePath=$"{root}/commerce/orders/{orderKey:D}/dispute/workspace";
                    var reviewPath=$"{root}/api/order-dispute-review/{orderKey:D}/workspace";
                    var finalJson=await Read(HttpMethod.Get,salePath,buyer);
                    var reviewJson=await Read(HttpMethod.Get,reviewPath,Admin);
                    var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                    var finalView=finalJson.Deserialize<OrderAfterSaleView>(options)!;
                    var reviewView=reviewJson.Deserialize<OrderAfterSaleView>(options)!;
                    Assert.IsTrue(finalView.Closed && finalView.RefundedAt.HasValue);
                    Assert.AreEqual(total,finalView.Paid);
                    Assert.AreEqual(secondaryPrice,finalView.ApprovedRefund);
                    Assert.AreEqual(0m,finalView.Frozen);
                    CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},finalView.Evidence.Select(item=>item.Party).ToArray());
                    CollectionAssert.AreEqual(new[]{keptKey,otherKey},reviewView.Lines.Select(item=>item.Key).ToArray());
                    Assert.AreEqual(deliveryKey,reviewView.Lines.Single(item=>item.MustRetain).ProofKey);
                    Assert.AreEqual(2,reviewView.Lines.Single(item=>item.MustRetain).DeliveryVersion);
                    foreach(var result in new[]{finalJson,reviewJson})
                    {
                        var raw=result.GetRawText();
                        Assert.IsFalse(raw.Contains(sourceKey.ToString("D")) || raw.Contains(requestKey.ToString("D")) || raw.Contains(sourceDigest!));
                    }
                    await ExpectPrivateReadDenied(materialPath,actors!["reviewer"].Person);
                    await ExpectPrivateReadDenied(deliveredPath,actors["reviewer"].Person);
                    await ExpectPrivateReadDenied(salePath,outsider);
                    await Expect(HttpMethod.Get,reviewPath,Owner,HttpStatusCode.Forbidden);
                    var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                        variant=="web"?category:Path.Combine(variant,category),"after-sale-checks.json"),Ct));
                    Assert.AreEqual(secondaryPrice,checks.GetProperty("expiredFreeze").GetDecimal());
                    Assert.AreEqual(409,checks.GetProperty("expiredSettlementStatus").GetInt32());
                    Assert.AreEqual(finalView.RefundKey,checks.GetProperty("refundKey").GetGuid());
                    var funds=await ReadRefundReceipt(finalView.RefundKey!.Value);
                    Assert.AreEqual(originalPayment,funds.PaymentKey);
                    Assert.AreEqual(earned,funds.Earned);
                    Assert.AreEqual(secondaryPrice,funds.Amount);
                    Assert.AreEqual(0m,funds.Residual);
                    var refundCount=await db.ExecuteScalarAsync<int>("""
                        SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                        """,new{orderKey});
                    Assert.AreEqual(1,refundCount);
                    await VerifyGatewayRefundAsync(gateway,originalPayment,orderKey,secondaryPrice);
                    await SaveTranscriptEvidence(variant+"-processing",new{category,draftKey,quoteKey,orderKey,minuteRate=primaryPrice,audioMinutes=3,
                        acceptedMinutes=1,undeliveredMinutes=2,allocations,acceptedVersion=deliveryKey,acceptedDigest,firstVersion=revisedKey,
                        source=new{requestKey,sourceKey,sourceDigest,worker,authorizedRead=true,noStore=true,reviewerDenied=true,
                            revokedDenied=true,expiredDenied=true,otherAccountsDenied=true,crossOrderPairs=assignedSources.Count-1},
                        final=finalView,review=reviewView,uiChecks=checks,funds,refundCount});
                    return;
                }
                var buyerCase=$"{root}/commerce/orders/{orderKey}/dispute";
                var caseId=(await Read(HttpMethod.Post,buyerCase,buyer,new{reason="仅收到第一项，第二项约定书面件未交付"})).GetProperty("id").GetGuid();
                var frozen=transcript?await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",new{orderKey}):0m;
                if(transcript)
                {
                    Assert.AreEqual(allocations![otherKey],frozen);
                    await Expect(HttpMethod.Post,secondary+"/deliver",worker,HttpStatusCode.Conflict,firstDelivery);
                }
                await Read(HttpMethod.Post,buyerCase+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="验收第一项书面版本，第二项缺书面文件"});
                await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,
                    new{requestId=Guid.NewGuid(),statement="工作人员称已经口头说明，暂无第二项书面版"});
                var adminCase=$"{root}/api/order-dispute-review/{orderKey}";
                var review=$"{root}/api/document-review/{orderKey}";
                var verdict=new{retain=new[]{keptKey},reason="保留已验收书面成果，另一项没有验收，按原价退款"};
                await Expect(HttpMethod.Post,adminCase+"/decision",Admin,HttpStatusCode.Conflict,new{refundAmount=secondaryPrice,verdict.reason});
                await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,verdict);
                var manifest=await Read(HttpMethod.Get,review,Admin);
                Assert.AreEqual(JsonValueKind.Null,manifest.GetProperty("lines").EnumerateArray()
                    .Single(line=>line.GetProperty("lineKey").GetGuid()==otherKey).GetProperty("deliveryKey").ValueKind);
                await ExpectPrivateReadDenied(deliveredPath,Admin);
                clock.Set(deadline.AddMinutes(1));
                await Expect(HttpMethod.Post,review,Admin,HttpStatusCode.Conflict,verdict with{retain=new[]{keptKey,otherKey}});
                settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
                var decision=await Read(HttpMethod.Post,review,Admin,verdict);
                var refundKey=decision.GetProperty("refundKey").GetGuid();
                Assert.AreEqual(earned,decision.GetProperty("earnedAmount").GetDecimal());
                Assert.AreEqual(secondaryPrice,decision.GetProperty("approvedRefund").GetDecimal());
                Assert.AreEqual(0m,decision.GetProperty("refundedAmount").GetDecimal());
                var pending=await Read(HttpMethod.Get,orderPath,buyer);
                Assert.AreEqual("RefundPending",pending.GetProperty("state").GetString());
                Assert.AreEqual("RefundPending",pending.GetProperty("lines").EnumerateArray()
                    .Single(line=>line.GetProperty("lineKey").GetGuid()==otherKey).GetProperty("finalDisposition").GetString());
                await Expect(HttpMethod.Post,adminCase+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
                settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
                await db.ExecuteAsync("UPDATE dbo.DocumentServiceRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
                Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,verdict)).GetProperty("refundKey").GetGuid());
                await wait(async()=>await db.ExecuteScalarAsync<int>(
                    "SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new{refundKey})==1);
                var receipt=await ReadRefundReceipt(refundKey);
                Assert.AreEqual(total,receipt.Paid);
                Assert.AreEqual(earned,receipt.Earned);
                Assert.AreEqual(secondaryPrice,receipt.Amount);
                Assert.AreEqual(0m,receipt.Residual);
                await VerifyGatewayRefundAsync(gateway,receipt.PaymentKey,orderKey,secondaryPrice);
                Assert.AreEqual(secondaryPrice,(await Read(HttpMethod.Post,review,Admin,verdict)).GetProperty("refundedAmount").GetDecimal());
                Assert.AreEqual("closed",(await Read(HttpMethod.Post,adminCase+"/refund",Admin,new{refundKey})).GetProperty("state").GetString());
                var final=(await Read(HttpMethod.Get,orderPath,buyer)).GetProperty("lines").EnumerateArray().ToArray();
                Assert.AreEqual("Retained",final.Single(line=>line.GetProperty("lineKey").GetGuid()==keptKey).GetProperty("finalDisposition").GetString());
                Assert.AreEqual("Refunded",final.Single(line=>line.GetProperty("lineKey").GetGuid()==otherKey).GetProperty("finalDisposition").GetString());
                TestContext.WriteLine($"DOCUMENT_REFUND\t{category}\t{variant}\t{requestKey}\t{sourceKey}\t{quoteKey}\t{approved.GetProperty("revision").GetInt32()}\t{orderKey}\t{receipt.PaymentKey}\t{keptKey}\t{otherKey}\t{deliveryKey}\t{revisedKey??"-"}\t{caseId}\t{refundKey}\t{receipt.FundTransactionId}\t{units}\t{total:F2}\t{earned:F2}\t{secondaryPrice:F2}");
                if(transcript)
                {
                    var refunds=await db.ExecuteScalarAsync<int>("""
                        SELECT count(*) FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@orderKey
                        """,new{orderKey});
                    Assert.AreEqual(1,refunds);
                    await VerifyGatewayRefundAsync(gateway,receipt.PaymentKey,orderKey,allocations![otherKey]);
                    if(transcriptSpecialty)
                    {
                        var expiry=request.accessUntil;
                        clock.Set(expiry.AddMilliseconds(-1));
                        await Read(HttpMethod.Get,materialPath,buyer);
                        await Expect(HttpMethod.Get,materialPath,worker,HttpStatusCode.NotFound);
                        var beforeExpiry=(await Read(HttpMethod.Get,buyerCase+"/workspace",buyer)).GetProperty("transcriptSource");
                        Assert.AreEqual(125,beforeExpiry.GetProperty("seconds").GetInt32());
                        Assert.IsFalse(beforeExpiry.GetProperty("expired").GetBoolean());
                        Assert.IsTrue(beforeExpiry.GetProperty("workerAccessRevoked").GetBoolean());
                        var roles=new Dictionary<string,int>();
                        clock.Set(expiry);
                        var atExpiry=(await Read(HttpMethod.Get,buyerCase+"/workspace",buyer)).GetProperty("transcriptSource");
                        Assert.IsTrue(atExpiry.GetProperty("expired").GetBoolean());
                        Assert.AreEqual(JsonValueKind.Null,atExpiry.GetProperty("purgedAt").ValueKind);
                        foreach(var (role,actor) in new[]{("buyer",buyer),("worker",worker),("merchant",Owner),("reviewer",Admin),("outsider",outsider)})
                        {
                            using var blocked=await SendAsync(api,HttpMethod.Get,materialPath,actor);
                            Assert.IsTrue(blocked.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden,$"过期原件仍可访问：{role}");
                            if(role is "buyer" or "worker")
                            {
                                Assert.AreEqual(HttpStatusCode.NotFound,blocked.StatusCode);
                                Assert.IsTrue(blocked.Headers.CacheControl?.NoStore==true);
                            }
                            roles[role]=(int)blocked.StatusCode;
                        }
                        var type=AppDomain.CurrentDomain.GetAssemblies()
                            .Single(a=>a.GetName().Name=="PlatformAdmin.API").GetType("eShop.PlatformAdmin.API.HostedShopCommerce",throwOnError:true)!;
                        var purge=type.GetMethod("PurgeExpiredTranscriptSourcesAsync")!;
                        Task<int> Sweep()=>(Task<int>)purge.Invoke(null,[db,clock.GetUtcNow(),Ct])!;
                        clock.Set(expiry.AddMilliseconds(-1));
                        Assert.AreEqual(0,await Sweep());
                        clock.Set(expiry);
                        Assert.AreEqual(1,await Sweep());
                        Assert.AreEqual(0,await Sweep());
                        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("""
                            SELECT SourceData IS NOT NULL FROM dbo.DocumentServiceRequest WHERE RequestKey=@fractionalRequest
                            """,new{fractionalRequest}));
                        var metadata=await db.QuerySingleAsync<(DateTime? PurgedAt,bool Removed,string Digest)>("""
                            SELECT SourcePurgedAt,SourceData IS NULL,SourceDigest FROM dbo.DocumentServiceRequest WHERE RequestKey=@requestKey
                            """,new{requestKey});
                        Assert.IsTrue(metadata.Removed && metadata.PurgedAt==expiry.UtcDateTime);
                        Assert.AreEqual(sourceDigest,metadata.Digest);
                        clock.Set(expiry.AddMilliseconds(-1));
                        await Expect(HttpMethod.Get,materialPath,buyer,HttpStatusCode.NotFound);
                        clock.Set(expiry);
                        await Read(HttpMethod.Get,deliveredPath,buyer);
                        var afterSale=await Read(HttpMethod.Get,buyerCase+"/workspace",buyer);
                        Assert.AreEqual(refundKey,afterSale.GetProperty("refundKey").GetGuid());
                        Assert.AreEqual(21.87m,afterSale.GetProperty("approvedRefund").GetDecimal());
                        var afterCleanup=afterSale.GetProperty("transcriptSource");
                        Assert.AreEqual(expiry,afterCleanup.GetProperty("purgedAt").GetDateTimeOffset());
                        Assert.AreEqual(JsonValueKind.Null,(await Read(HttpMethod.Get,adminCase+"/workspace",Admin)).GetProperty("transcriptSource").ValueKind);
                        if(clientFlow is not null) await clientFlow;
                        else if(actors is not null && artifacts is not null)
                            await RunTimedFulfillmentScreensAsync(api,actors,"S22","web",orderKey,Path.Combine(artifacts,"web"),
                                new{transcriptExpiryView=true});
                        await SaveTranscriptEvidence(transcriptClients?variant+"-seconds-expiry":"S22-seconds-expiry",new
                        {
                            draftKey,requestKey,sourceKey,sourceDigest,format="audio/wav",audioSeconds=125,minuteRate=primaryPrice,
                            quoteKey,orderKey,retainedSeconds=20,missingSeconds=105,allocations,frozen,refunds,receipt,caseId,
                            acceptedVersion=deliveryKey,acceptedDigest,quote=latest,expiresAt=expiry,purgedAt=metadata.PurgedAt,
                            onlineCiphertextRemoved=metadata.Removed,rolesAtExpiry=roles,blockedFormats,orderSourceStatus=new{beforeExpiry,atExpiry,afterCleanup},
                            fractionalProbe=new{request=fractionalRequest,measuredSeconds=124.5m,billedSeconds=125,unexpiredPreserved=true},
                            deliveredTextStillAccessible=true,originalPaymentRefunded=true
                        });
                        return;
                    }
                    await SaveTranscriptEvidence(listingTrial?variant+"-processing":"S22-partial-refund",new{draftKey,requestKey,sourceKey,sourceDigest,quoteKey,orderKey,
                        allocations,firstLine=keptKey,secondLine=otherKey,firstVersion=revisedKey,acceptedVersion=deliveryKey,caseId,receipt,minuteRate=primaryPrice,
                        audioMinutes=3,acceptedMinutes=1,undeliveredMinutes=2,frozen,refunds});
                }

                Task<ServiceTestPayment> ReadRefundReceipt(Guid key)=>db.QuerySingleAsync<ServiceTestPayment>("""
                    SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                        coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                    FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                    LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
                    WHERE o.ShopOrderKey=@orderKey AND r.RefundKey=@key
                    """,new{orderKey,key});
            }
        }

        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }

        async Task ExpectPrivateReadDenied(string path,Guid actor)
        {
            using var response=await SendAsync(api,HttpMethod.Get,path,actor,null);
            Assert.IsTrue(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
                $"Sensitive document read returned {response.StatusCode}, expected denial. {path}");
        }

        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(status,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }
    private sealed record TranscriptAllocation(Guid LineKey,decimal Amount);

    private async Task SaveTranscriptEvidence(string name,object evidence)
    {
        var directory=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS");
        if(string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory,name+".json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}),Ct);
    }

    private static string SyntheticTranscriptAudio(int minutes,int seconds=0,int trimSamples=0)
    {
        var data=new byte[(minutes*60+seconds)*8000-trimSamples];
        Array.Fill(data,(byte)128);
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(data.Length+36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(8000);
        writer.Write((short)1);
        writer.Write((short)8);
        writer.Write("data"u8);
        writer.Write(data.Length);
        writer.Write(data);
        return Convert.ToBase64String(stream.ToArray());
    }
}
