using System.Diagnostics;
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
    public Task ApplianceRepairBrowserConnectsCatalogToSettlement()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL")))
            Assert.Inconclusive("Build Shop.RepairBrowserHost and set ESHOP_TEST_REPAIR_WEB_DLL for the isolated browser run.");
        return VerifyTradeAsync("S04", 0, repairBrowser: true);
    }

    [TestMethod]
    public Task FixedInspectionBrowserSeparatesDiagnosisFromPaidRepair()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL")))
            Assert.Inconclusive("Build Shop.RepairBrowserHost and set ESHOP_TEST_REPAIR_WEB_DLL.");
        return VerifyTradeAsync("S28",0,inspectionBrowser:true);
    }

    [TestMethod]
    public Task FixedInspectionS28AfterSaleOnThreePlatforms()=>
        VerifyTradeAsync("S28",0,inspectionBrowser:true,afterSaleScreens:true);

    [TestMethod]
    public Task FixedInspectionS28PostsAndRefundsItsOwnPayment()
    {
        if(Environment.GetEnvironmentVariable("ESHOP_TEST_INSPECTION_ACCOUNTING")!="1")
            Assert.Inconclusive("Enable the isolated S28 accounting acceptance fixture.");
        return VerifyTradeAsync("S28",0,inspectionBrowser:true);
    }

    private async Task VerifyInspectionFromBrowserAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,IConfiguration settings,Func<JsonElement,Guid,Task> pay,bool threePlatforms)
    {
        const string root="/api/hosted-shops/1";
        const string listings=root+"/api/listing-templates";
        var draftKey=Guid.NewGuid();
        using var templates=await SendAsync(api,HttpMethod.Get,listings,Owner);
        var template=(await templates.Content.ReadFromJsonAsync<ListingEditTemplate[]>(Ct))!.Single(t=>t.Code=="S28");
        var fields=new Dictionary<string,string>
        {
            ["description"]="固定价检测，维修人工及配件另行确认付款。",
            ["scope"]="家用壁挂空调。检查排水、异响和制冷状态。",
            ["region"]="城北片区（隔离）",
            ["schedule"]="测试时段，联系后确认上门安排",
            ["visit_fee"]="60",
            ["delivery"]="本次上门结束交付检测结论及维修建议",
            ["cancel"]="到场前取消按测试约定处理"
        };
        foreach (var field in template.Fields.Where(f=>f.Key.StartsWith("evidence_",StringComparison.Ordinal)))
            fields[field.Key]=field.Options![0];
        using var created=await SendAsync(api,HttpMethod.Put,$"{listings}/drafts/{draftKey:D}",Owner,
            new SaveListingEditDraft(template.Code,template.Version,"空调上门检测",fields,0));
        Assert.AreEqual(HttpStatusCode.OK,created.StatusCode,await created.Content.ReadAsStringAsync(Ct));
        var saved=(await created.Content.ReadFromJsonAsync<ListingEditDraft>(Ct))!;
        Assert.IsEmpty(saved.MissingFields);
        var galleryPath=$"{listings}/galleries/draft/{draftKey:D}";
        using var galleryReply=await SendAsync(api,HttpMethod.Get,galleryPath,Owner);
        galleryReply.EnsureSuccessStatusCode();
        var gallery=(await galleryReply.Content.ReadFromJsonAsync<ListingGallery>(Ct))!;
        var sample=gallery.Samples.Single();
        using var add=await SendAsync(api,HttpMethod.Post,$"{galleryPath}/samples/{sample.ImageKey:D}?revision={gallery.Revision}",Owner);
        add.EnsureSuccessStatusCode();
        var withSample=(await add.Content.ReadFromJsonAsync<ListingGallery>(Ct))!;
        using var choose=await SendAsync(api,HttpMethod.Put,galleryPath,Owner,
            new SaveListingGallery(withSample.Revision,[sample.ImageKey],sample.ImageKey));
        choose.EnsureSuccessStatusCode();
        var inspection=$"{root}/commerce/repair-inspection/{draftKey:D}";
        var buyer=actors["customer"].Person;
        using var disabled=await SendAsync(api,HttpMethod.Get,inspection,buyer);
        Assert.AreEqual(HttpStatusCode.NotFound,disabled.StatusCode);
        settings["LocalCommerce:RepairInspectionShopId"]="1";
        settings["LocalCommerce:RepairInspectionDraftKey"]=draftKey.ToString("D");
        using(var wrong=await SendAsync(api,HttpMethod.Get,$"{root}/commerce/repair-inspection/{Guid.NewGuid():D}",buyer))
            Assert.AreEqual(HttpStatusCode.NotFound,wrong.StatusCode);
        using(var tamper=await SendAsync(api,HttpMethod.Post,inspection+"/checkout",buyer,
            new{requestId=Guid.NewGuid(),address="隔离地址",expectedTotal=1m,expectedRevision=saved.Revision}))
            Assert.AreEqual(HttpStatusCode.Conflict,tamper.StatusCode,await tamper.Content.ReadAsStringAsync(Ct));

        if(threePlatforms)
        {
            await VerifyFixedInspectionThreePlatformsAsync(api,db,gateway,actors,pay,draftKey,saved.TemplateVersion,sample.ImageKey);
            return;
        }
        var accounting=TestContext.TestName==nameof(FixedInspectionS28PostsAndRefundsItsOwnPayment);
        var inputs=new Dictionary<string,string>
        {
            ["REPAIR_FIXTURE_INSPECTION_DRAFT"]=draftKey.ToString("D")
        };
        if(accounting)
        {
            settings["LocalCommerce:RepairMockAccountingEnabled"]="true";
            inputs["INSPECTION_ACCOUNTING_API"]=api.BaseAddress!.AbsoluteUri;
            inputs["INSPECTION_ACCOUNTING_GATEWAY"]=gateway.AbsoluteUri;
            inputs["INSPECTION_ACCOUNTING_MERCHANT"]=actors["merchant"].Token;
        }
        var artifacts=await RunCommerceBrowserAsync(api,actors,"appliance-inspection-live.cjs",inputs,listingWorkspace:true);
        using var document=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts,"browser-orders.json"),Ct));
        var main=document.RootElement.GetProperty("main").GetGuid();
        var extra=document.RootElement.GetProperty("extra").GetGuid();
        var rows=(await db.QueryAsync<InspectionPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                a.Amount AS Earned,(SELECT string_agg(x.ProductName,E'\n' ORDER BY x.Id) FROM dbo.ShopOrderItem x WHERE x.ShopOrderId=o.Id) AS Lines
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            WHERE o.ShopOrderKey IN (@main,@extra) AND o.DeliveryStatus=2
            """,new{main,extra})).ToDictionary(row=>row.OrderKey);
        Assert.HasCount(2,rows);
        Assert.AreEqual(60m,rows[main].Paid);
        Assert.AreEqual(140m,rows[extra].Paid);
        Assert.AreEqual("上门检测费",rows[main].Lines);
        Assert.AreEqual("维修人工（分钟）\n排水软管",rows[extra].Lines);
        foreach(var payment in rows.Values)
        {
            Assert.AreEqual(0m,payment.Residual);
            Assert.AreEqual(payment.Paid,payment.Earned);
            await VerifyGatewayRefundAsync(gateway,payment.PaymentKey,payment.OrderKey,0m);
        }
        var state=await db.QuerySingleAsync<InspectionState>("""
            SELECT b.State,b.RepairStartedAt,q.QuoteId,b.ChangeId,b.ReportId FROM dbo.RepairOrder b
            JOIN dbo.ShopOrder o ON o.Id=b.OrderId JOIN dbo.RepairQuote q ON q.QuoteId=b.QuoteId
            WHERE o.ShopOrderKey=@main AND q.InspectionDraftKey=@draftKey
            """,new{main,draftKey});
        Assert.AreEqual("Finished",state.State);
        Assert.IsNotNull(state.RepairStartedAt);
        var disputed=document.RootElement.GetProperty("disputed").GetGuid();
        var refunded=await db.QuerySingleAsync<InspectionRefund>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,r.RefundKey,r.Amount,r.FundTransactionId,d.Id AS DisputeId
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id JOIN dbo.HostedOrderDispute d ON d.OrderId=o.Id
            WHERE o.ShopOrderKey=@disputed AND o.PrepaidAmount=0
            """,new{disputed});
        Assert.AreEqual(60m,refunded.Amount);
        Assert.AreEqual(document.RootElement.GetProperty("refund").GetGuid(),refunded.RefundKey);
        Assert.AreEqual(document.RootElement.GetProperty("dispute").GetGuid(),refunded.DisputeId);
        await VerifyGatewayRefundAsync(gateway,refunded.PaymentKey,disputed,60m);
        if(accounting)
        {
            Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType='RepairReceipt'"));
            Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType='Refund'"));
            Assert.AreEqual(6,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.Voucher WHERE Status=1"));
        }
        await File.WriteAllTextAsync(Path.Combine(artifacts,"payment-receipts.json"),
            JsonSerializer.Serialize(new{draftKey,state,main=rows[main],extra=rows[extra],refunded,disabled=404,wrongDraft=404,changedPrice=409},
                new JsonSerializerOptions{WriteIndented=true}),Ct);
    }

    private async Task VerifyFixedInspectionThreePlatformsAsync(HttpClient api,NpgsqlConnection db,Uri gateway,
        Dictionary<string,RepairBrowserActor> actors,Func<JsonElement,Guid,Task> pay,Guid draftKey,int templateVersion,Guid image)
    {
        const string root="/api/hosted-shops/1";
        var buyer=actors["customer"].Person;
        var other=actors["other"].Person;
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var artifacts=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS")!;
        var web=Path.Combine(artifacts,"web");
        Directory.CreateDirectory(web);
        Environment.SetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS",web);
        try
        {
            await RunCommerceBrowserAsync(api,actors,"appliance-inspection-live.cjs",new()
            {
                ["REPAIR_FIXTURE_INSPECTION_DRAFT"]=draftKey.ToString("D"),
                ["REPAIR_FIXTURE_INSPECTION_CHECKOUT_ONLY"]="1"
            },listingWorkspace:true);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS",artifacts);
        }
        await File.WriteAllTextAsync(Path.Combine(artifacts,"web-receipts.json"),JsonSerializer.Serialize(new[]{
            new{code="S28",draftKey,templateVersion,second=image,quantity=1,trial=new{windows=(Guid?)null,android=(Guid?)null}}
        },options),Ct);
        await RunSampleNativeAsync(api,actors["merchant"].Token,actors["customer"].Token,"windows,android");
        var unique=new HashSet<Guid>();
        foreach(var platform in new[]{"web","windows","android"})
        {
            var folder=platform=="web"?web:Path.Combine(artifacts,platform,"S28");
            using var receipt=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder,"order.json"),Ct));
            var key=receipt.RootElement.GetProperty("orderKey").GetGuid();
            Assert.AreEqual(60m,receipt.RootElement.GetProperty("total").GetDecimal());
            Assert.AreEqual(draftKey,receipt.RootElement.GetProperty("draftKey").GetGuid());
            Assert.IsTrue(unique.Add(key));

            var customer=$"{root}/commerce/repair-orders/{key:D}";
            var merchant=$"{root}/api/repair/orders/{key:D}";
            var dispute=$"{root}/commerce/orders/{key:D}/dispute";
            var workspace=$"{root}/api/order-dispute-review/{key:D}/workspace";
            await Call(HttpMethod.Post,merchant+"/start",Owner,HttpStatusCode.Conflict);
            var payment=await Call(HttpMethod.Post,$"{root}/commerce/payment/{key:D}",buyer);
            Assert.AreEqual(60m,payment.GetProperty("total").GetDecimal());
            await pay(payment,key);
            var mainPayment=await db.QuerySingleAsync<Guid>("""
                SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                WHERE o.ShopOrderKey=@key AND p.Status='Applied' AND o.ConfirmedPaidAmount=60 AND o.PrepaidAmount=60
                """,new{key});
            var initial=await Call(HttpMethod.Get,customer,buyer);
            Assert.AreEqual(JsonValueKind.Null,initial.GetProperty("extra").ValueKind);
            await Call(HttpMethod.Get,customer,other,HttpStatusCode.NotFound);
            await Call(HttpMethod.Post,merchant+"/start",Owner);
            var quote=await Call(HttpMethod.Post,merchant+"/change",Owner,data:new
            {
                partCount=1,note="隔离验收，维修人工与排水软管分别报价。",laborMinutes=30,laborRate=2m,
                partName="排水软管",partPrice=80m
            });
            Assert.AreEqual(140m,quote.GetProperty("total").GetDecimal());
            Assert.AreEqual(2m,quote.GetProperty("laborRate").GetDecimal());
            Assert.AreEqual(80m,quote.GetProperty("partPrice").GetDecimal());
            var unconfirmed=await Call(HttpMethod.Post,merchant+"/start-repair",Owner,HttpStatusCode.Conflict);
            var attemptedReport=new{quantities=new{visitDone=true,laborMinutes=0,partsUsed=0,
                extraPartsUsed=1,extraLaborMinutes=30},note="验证不可登记未付款的维修或配件。"};
            await Call(HttpMethod.Post,merchant+"/report",Owner,HttpStatusCode.Conflict,attemptedReport);
            var addOn=Guid.NewGuid();
            var changeId=quote.GetProperty("changeId").GetGuid();
            var checkout=new{requestId=addOn,changeId,expectedTotal=140m};
            await Call(HttpMethod.Post,customer+"/change-checkout",other,HttpStatusCode.NotFound,checkout);
            await Call(HttpMethod.Post,customer+"/change-checkout",buyer,HttpStatusCode.Conflict,checkout with{expectedTotal=60m});
            await Call(HttpMethod.Post,customer+"/change-checkout",buyer,data:checkout);
            var unpaid=await Call(HttpMethod.Post,merchant+"/start-repair",Owner,HttpStatusCode.Conflict);
            await Call(HttpMethod.Post,merchant+"/report",Owner,HttpStatusCode.Conflict,attemptedReport);
            var preDispute=await Call(HttpMethod.Get,customer,buyer);
            Assert.IsFalse(preDispute.GetProperty("repairStarted").GetBoolean());
            Assert.AreEqual(0m,preDispute.GetProperty("extra").GetProperty("paid").GetDecimal());
            Assert.AreEqual(JsonValueKind.Null,preDispute.GetProperty("report").ValueKind);
            await Call(HttpMethod.Post,customer+$"/reports/{Guid.NewGuid():D}/accept",buyer,HttpStatusCode.Conflict);
            await VerifyGatewayRefundAsync(gateway,mainPayment,key,0m);

            var output=Path.Combine(artifacts,platform,"after-sale");
            await RunTimedFulfillmentScreensAsync(api,actors,"S28",platform,key,output,new
            {
                afterSale=true,reviewerToken=actors["reviewer"].Token
            });
            var sale=(await Call(HttpMethod.Get,dispute+"/workspace",buyer)).Deserialize<OrderAfterSaleView>(options)!;
            await Call(HttpMethod.Get,dispute+"/workspace",other,HttpStatusCode.NotFound);
            await Call(HttpMethod.Get,workspace,Owner,HttpStatusCode.Forbidden);
            var reviewView=(await Call(HttpMethod.Get,workspace,Admin)).Deserialize<OrderAfterSaleView>(options)!;
            var report=await Call(HttpMethod.Get,customer,buyer);
            Assert.AreEqual(JsonValueKind.Null,report.GetProperty("report").ValueKind);
            Assert.IsFalse(report.GetProperty("repairStarted").GetBoolean());
            Assert.IsTrue(sale.Closed && sale.RefundedAt.HasValue);
            Assert.AreEqual(60m,sale.Paid);
            Assert.AreEqual(60m,sale.ApprovedRefund);
            Assert.AreEqual(0m,sale.Frozen);
            Assert.IsFalse(reviewView.Lines.Single().CanRetain);
            CollectionAssert.AreEquivalent(new[]{"buyer","merchant"},sale.Evidence.Select(e=>e.Party).ToArray());
            var checks=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(output,
                platform=="web"?"S28":Path.Combine(platform,"S28"),"after-sale-checks.json"),Ct));
            Assert.AreEqual(409,checks.GetProperty("blockedDecisionBeforeBothEvidence").GetInt32());
            Assert.AreEqual(sale.RefundKey,checks.GetProperty("refundKey").GetGuid());
            var refunded=await db.QuerySingleAsync<InspectionRefund>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,r.RefundKey,r.Amount,r.FundTransactionId,d.Id AS DisputeId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id JOIN dbo.HostedOrderDispute d ON d.OrderId=o.Id
                WHERE o.ShopOrderKey=@key AND o.PrepaidAmount=0
                """,new{key});
            Assert.AreEqual(60m,refunded.Amount);
            Assert.AreEqual(mainPayment,refunded.PaymentKey);
            Assert.AreEqual(sale.RefundKey,refunded.RefundKey);
            var addOnStatus=await db.QuerySingleAsync<InspectionAddOn>("""
                SELECT OrderStatus,PaymentStatus,ConfirmedPaidAmount AS Paid,
                    (SELECT count(*) FROM dbo.ShopRefund WHERE ShopOrderId=o.Id) AS RefundCount
                FROM dbo.ShopOrder o WHERE o.ShopOrderKey=@addOn
                """,new{addOn});
            Assert.AreEqual(new InspectionAddOn(4,0,0m,0),addOnStatus);
            await VerifyGatewayRefundAsync(gateway,mainPayment,key,60m);
            await File.WriteAllTextAsync(Path.Combine(artifacts,$"{platform}-processing.json"),JsonSerializer.Serialize(new
            {
                draftKey,orderKey=key,addOn,quote,initial,preDispute,unconfirmed,unpaid,addOnStatus,refunded,uiChecks=checks,
                final=sale,review=reviewView,refundCount=1
            },new JsonSerializerOptions{WriteIndented=true}),Ct);
        }

        async Task<JsonElement> Call(HttpMethod method,string path,Guid person,HttpStatusCode expected=HttpStatusCode.OK,object? data=null)
        {
            using var response=await SendAsync(api,method,path,person,data);
            var body=await response.Content.ReadAsStringAsync(Ct);
            Assert.AreEqual(expected,response.StatusCode,$"{method} {path} {body}");
            if(string.IsNullOrWhiteSpace(body)) return default;
            using var json=JsonDocument.Parse(body);
            return json.RootElement.Clone();
        }
    }

    private sealed record InspectionAddOn(short OrderStatus,short PaymentStatus,decimal Paid,long RefundCount);
    private sealed record InspectionPayment(Guid OrderKey,Guid PaymentKey,decimal Paid,decimal Residual,decimal Earned,string Lines);
    private sealed record InspectionState(string State,DateTime? RepairStartedAt,Guid QuoteId,Guid ChangeId,Guid ReportId);
    private sealed record InspectionRefund(Guid OrderKey,Guid PaymentKey,Guid RefundKey,decimal Amount,long FundTransactionId,Guid DisputeId);

    private sealed record RepairBrowserActor(Guid Person, string Token);

    private Dictionary<string, RepairBrowserActor> NewRepairBrowserActors() => new()
    {
        ["customer"] = new(Guid.NewGuid(), Guid.NewGuid().ToString("N")),
        ["merchant"] = new(Owner, Guid.NewGuid().ToString("N")),
        ["reviewer"] = new(Admin, Guid.NewGuid().ToString("N")),
        ["other"] = new(Guid.NewGuid(), Guid.NewGuid().ToString("N"))
    };

    private async Task VerifyRepairFromBrowserAsync(HttpClient api, NpgsqlConnection db, Uri gateway,
        Dictionary<string, RepairBrowserActor> actors)
    {
        const string root = "/api/hosted-shops/1";
        var normalQuote = Guid.NewGuid();
        var disputeQuote = Guid.NewGuid();
        foreach (var quoteId in new[] { normalQuote, disputeQuote })
        {
            using var response = await SendAsync(api, HttpMethod.Post, root + "/api/repair/quotes", Owner, new
            {
                quoteId, buyer = actors["customer"].Person, address = "城北片区隔离测试地址",
                workScope = "壁挂式空调排水异常上门检修、通电试机", visitFee = 60m, laborRate = 2m,
                laborMinutes = 30, partName = "同规格排水软管（示例）", partPrice = 80m, partCount = 1
            });
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        var artifacts = await RunCommerceBrowserAsync(api, actors, "appliance-repair-live.cjs", new Dictionary<string, string>
        {
            ["REPAIR_FIXTURE_NORMAL_QUOTE"] = normalQuote.ToString("D"),
            ["REPAIR_FIXTURE_DISPUTE_QUOTE"] = disputeQuote.ToString("D")
        });
        using var journeys = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts, "browser-orders.json"), Ct));
        var normal = await CheckAsync(journeys.RootElement.GetProperty("normal"), 80m, 0m, 0m);
        var disputed = await CheckAsync(journeys.RootElement.GetProperty("disputed"), 160m, 20m, 80m);
        var caseState = await db.QuerySingleAsync<Guid>("""
            SELECT d.Id FROM dbo.HostedOrderDispute d JOIN dbo.ShopOrder o ON o.Id=d.OrderId
            WHERE o.ShopOrderKey=@key AND d.RefundKey IS NOT NULL
            """, new { key = disputed[0].OrderKey });
        var audit = new { normalQuote, disputeQuote, caseState, normal, disputed };
        var json = JsonSerializer.Serialize(audit, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(artifacts, "payment-receipts.json"), json, Ct);
        TestContext.WriteLine(json);

        async Task<ServiceTestPayment[]> CheckAsync(JsonElement journey, decimal extraPaid, decimal mainRefund, decimal extraRefund)
        {
            var mainKey = journey.GetProperty("main").GetGuid();
            var extraKey = journey.GetProperty("extra").GetGuid();
            var rows = (await db.QueryAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    a.Amount AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
                LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
                WHERE o.ShopOrderKey IN (@mainKey,@extraKey) AND o.DeliveryStatus=2
                """, new { mainKey, extraKey })).ToDictionary(x => x.OrderKey);
            Assert.HasCount(2, rows);
            var main = rows[mainKey];
            var extra = rows[extraKey];
            await CheckPaymentAsync(main, 200m, mainRefund);
            await CheckPaymentAsync(extra, extraPaid, extraRefund);
            return [main, extra];
        }

        async Task CheckPaymentAsync(ServiceTestPayment payment, decimal paid, decimal refund)
        {
            Assert.AreEqual(paid, payment.Paid);
            Assert.AreEqual(paid - refund, payment.Earned);
            Assert.AreEqual(0m, payment.Residual);
            Assert.AreEqual(refund, payment.Amount ?? 0);
            if (refund > 0)
            {
                Assert.IsNotNull(payment.RefundKey);
                Assert.IsNotNull(payment.FundTransactionId);
            }
            await VerifyGatewayRefundAsync(gateway, payment.PaymentKey, payment.OrderKey, refund);
        }
    }

    private async Task<string> RunCommerceBrowserAsync(HttpClient api, Dictionary<string, RepairBrowserActor> actors,
        string script, Dictionary<string, string> inputs, Action<string>? poll = null, bool listingWorkspace = false)
    {
        var web = FreeLoopbackUri();
        var bootstrap = Guid.NewGuid().ToString("N");
        var artifacts = Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS")
            ?? throw new InvalidOperationException("Set ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS for the acceptance evidence.");
        var repo = Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_REPO")
            ?? throw new InvalidOperationException("Set ESHOP_TEST_REPAIR_REPO to the source checkout being verified.");
        Directory.CreateDirectory(artifacts);
        var webStart = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = repo };
        webStart.ArgumentList.Add(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL")!);
        webStart.Environment["REPAIR_FIXTURE_API"] = api.BaseAddress!.AbsoluteUri;
        webStart.Environment["REPAIR_FIXTURE_WEB"] = web.AbsoluteUri;
        webStart.Environment["REPAIR_FIXTURE_BOOTSTRAP"] = bootstrap;
        foreach(var (name,value) in inputs.Where(input=>input.Key.StartsWith("REPAIR_FIXTURE_",StringComparison.Ordinal)))
            webStart.Environment[name]=value;
        if(inputs.TryGetValue("REPAIR_FIXTURE_INSPECTION_DRAFT",out var draft))
            webStart.Environment["REPAIR_FIXTURE_INSPECTION_DRAFT"]=draft;
        if (listingWorkspace) webStart.Environment["LISTING_FIXTURE_WORKSPACE"] = "1";
        foreach (var actor in actors)
        {
            webStart.Environment["REPAIR_FIXTURE_TOKEN_" + actor.Key] = actor.Value.Token;
            webStart.Environment["REPAIR_FIXTURE_PERSON_" + actor.Key] = actor.Value.Person.ToString("D");
        }
        using var webProcess = Process.Start(webStart)!;
        try
        {
            using var client = new HttpClient { BaseAddress = web };
            var stop = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                Assert.IsFalse(webProcess.HasExited, "The isolated WebApp exited.");
                try
                {
                    using var ready = await client.GetAsync("/fixture/ready", Ct);
                    if (ready.IsSuccessStatusCode) break;
                }
                catch (HttpRequestException) { }
                Assert.IsTrue(DateTime.UtcNow < stop, "The isolated WebApp did not start.");
                await Task.Delay(150, Ct);
            }

            var nodeStart = new ProcessStartInfo(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_NODE") ?? "node")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = repo
            };
            nodeStart.ArgumentList.Add(Path.Combine(repo, "tests", "WebApp.UnitTests", script));
            nodeStart.Environment["REPAIR_FIXTURE_WEB"] = web.AbsoluteUri;
            nodeStart.Environment["REPAIR_FIXTURE_BOOTSTRAP"] = bootstrap;
            foreach (var (name, value) in inputs) nodeStart.Environment[name] = value;
            using var browser = Process.Start(nodeStart)!;
            try
            {
                var output = browser.StandardOutput.ReadToEndAsync(Ct);
                var errors = browser.StandardError.ReadToEndAsync(Ct);
                var exit = browser.WaitForExitAsync(Ct);
                while (poll is not null && !exit.IsCompleted)
                {
                    poll(artifacts);
                    await Task.WhenAny(exit, Task.Delay(100, Ct));
                }
                await exit;
                TestContext.WriteLine(await output);
                Assert.AreEqual(0, browser.ExitCode, await errors);
            }
            finally
            {
                if (!browser.HasExited) browser.Kill(entireProcessTree: true);
            }

            return artifacts;
        }
        finally
        {
            if (!webProcess.HasExited) webProcess.Kill(entireProcessTree: true);
            await webProcess.WaitForExitAsync(CancellationToken.None);
        }

    }
}
