using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using eShop.Shop.API;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task HostedScanToPayPickupAndRefundReconcile() => WithShopsAsync(async fixture =>
    {
        var executable=Environment.GetEnvironmentVariable("ESHOP_TEST_MOCKPAY_DLL");
        if(string.IsNullOrWhiteSpace(executable)) Assert.Inconclusive("Set ESHOP_TEST_MOCKPAY_DLL.");
        await using var host=await OpenHostedAsync(fixture,loopback:true);
        host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName=Environments.Development;
        var settings=host.Services.GetRequiredService<IConfiguration>();
        var secret=Guid.NewGuid().ToString("N");
        settings["StockPayments:ShopSecret"]=secret;
        settings["RefundCallbacks:ShopSecret"]=secret;
        settings["RefundCallbacks:RequireEventEnvelope"]="true";
        settings["LocalCommerce:OrderDisputesEnabled"]="true";
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var gateway=new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
        listener.Stop();
        settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;

        using var api=new HttpClient{BaseAddress=new Uri(host.Urls.Single())};
        using var pay=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=gateway};
        await using var db=new NpgsqlConnection(fixture.FirstShop);
        await using var platform=new NpgsqlConnection(fixture.Platform);
        await db.OpenAsync(Ct);
        await platform.ExecuteAsync("UPDATE dbo.Shop SET SupportsPickup=true WHERE Id IN (1,2)");
        var (product,warehouse)=await SeedRealTimeProductAsync(db,10);
        var cashier=Guid.NewGuid();
        var buyer=Guid.NewGuid();

        await platform.ExecuteAsync("""
            INSERT INTO dbo.Person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,
                Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
            VALUES(@buyer,@buyer::text,1,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
            """, new { buyer });
        const string community = "/api/community-captains";
        const string customerService = community + "/customer-service";
        const string reminderFeed = "/api/trade-reminders";
        var createdDistrict = await Read(HttpMethod.Post, community + "/districts", Admin,
            new { name = "首轮隔离试点", text = "合成验收" });
        var district = createdDistrict.GetProperty("id").GetGuid();
        var version = createdDistrict.GetProperty("version").GetInt64();
        await DistrictCommand(Admin, "appoint", new { personId = Owner });
        await DistrictCommand(Admin, "customer", new { personId = buyer });
        await DistrictCommand(Admin, "shop", new { shopId = 1 });
        settings["CommunityService:PilotDistrictId"] = district.ToString("D");
        settings["TradeReminders:Enabled"] = "true";
        settings["RepeatPurchase:Enabled"] = "true";
        settings["RepeatPurchase:Shops:1:ProductIds"] = product.ToString();
        await Read(HttpMethod.Post, customerService + "/" + district, buyer,
            new { action = "service-work", kind = "咨询", name = "首轮隔离事项", text = "合成咨询" });
        var work = await Work();
        var workId = work.GetProperty("id").GetGuid();
        Assert.AreEqual("待受理", work.GetProperty("state").GetString());
        version++;
        await DistrictCommand(Owner, "work", new { itemId = workId, state = "办理中" });
        Assert.AreEqual("办理中", (await Work()).GetProperty("state").GetString());

        // This scenario explicitly includes local member points; platform checkout alone no longer enrolls buyers.
        await db.ExecuteAsync("INSERT INTO dbo.MemberPointAccount(MemberCode,PersonId) VALUES('PICKUP-OPTED-IN',@buyer)",new{buyer});
        const string barcode="6901234567892";
        await db.ExecuteAsync("""
            UPDATE dbo.Product SET Gtin=@barcode WHERE Id=@product;
            INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@cashier,'Cashier');
            INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled)
            VALUES('PICKUP10','自提验收券',true,10,true)
            """,new{product,barcode,cashier});
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        start.ArgumentList.Add(executable!);
        start.Environment["DOTNET_ENVIRONMENT"]="Development";
        start.Environment["ASPNETCORE_ENVIRONMENT"]="Development";
        start.Environment["MockPay__BaseUrl"]=gateway.AbsoluteUri;
        start.Environment["MockPay__CallbackOrigin"]=host.Urls.Single();
        start.Environment["MockPay__Secret"]=secret;
        using var process=Process.Start(start)!;
        var stdout=process.StandardOutput.ReadToEndAsync(Ct);
        var stderr=process.StandardError.ReadToEndAsync(Ct);

        const string root="/api/hosted-shops/1";
        const string commerce=root+"/commerce";
        const string pos=root+"/api/shop/pos";
        try
        {
            await Wait(async()=>
            {
                if(process.HasExited)throw new InvalidOperationException(await stderr);
                try{using var ready=await pay.GetAsync("/admin",Ct);return ready.IsSuccessStatusCode;}
                catch(HttpRequestException){return false;}
            });
            var entry=(await Read(HttpMethod.Post,commerce+"/pickup/entry/rotate",Owner)).GetProperty("code").GetString()!;
            var secondEntry=(await Read(HttpMethod.Post,commerce+"/pickup/entry/rotate",Owner)).GetProperty("code").GetString()!;
            await Expect(HttpMethod.Post,commerce+"/pickup/entry",buyer,HttpStatusCode.Forbidden,new{code=entry});
            await Expect(HttpMethod.Post,commerce+"/pickup/entry/rotate",Viewer,HttpStatusCode.Forbidden);
            await Expect(HttpMethod.Post,"/api/hosted-shops/2/commerce/pickup/entry",buyer,HttpStatusCode.Forbidden,new{code=secondEntry});
            await Read(HttpMethod.Post,commerce+"/pickup/entry",buyer,new{code=secondEntry});
            await Expect(HttpMethod.Post,commerce+"/pickup/product",buyer,HttpStatusCode.NotFound,new{entryCode=secondEntry,barcode="unknown"});
            var terminal=(await Read(HttpMethod.Post,pos+"/terminals",Owner,new PosTerminalInput(Guid.NewGuid(),"Pickup",warehouse),"pickup-terminal"))
                .GetProperty("id").GetInt64();

            var first=await Checkout(3);
            await Expect(HttpMethod.Post,pos+"/pickup/preview",Viewer,HttpStatusCode.Forbidden,new PosPickupInput("PICKUP:1:"+new string('0',32),terminal));
            Assert.AreEqual(new StockBalance(10,3,7,30),await StockAsync(db,product));
            Assert.IsFalse(first.TryGetProperty("pickupCode",out var codeBefore)&&codeBefore.ValueKind==JsonValueKind.String);
            await Pay(first);
            var ready=await Order(first);
            Assert.IsFalse(ready.TryGetProperty("canRepeatPurchase", out var canRepeatBeforePickup) && canRepeatBeforePickup.GetBoolean());
            var readyEvents = await Feed();
            Assert.AreEqual(1, readyEvents.Count(row => row.GetProperty("kind").GetString() == "pickup-ready"
                && row.GetProperty("requestId").GetGuid() == Id(first)));
            Assert.IsFalse((await Read(HttpMethod.Get, reminderFeed, OtherOwner)).GetProperty("available").GetBoolean());
            Assert.AreEqual("ready",ready.GetProperty("pickupStatus").GetString());
            var code=ready.GetProperty("pickupCode").GetString()!;
            var previewRequest=new PosPickupInput(code,terminal);
            var preview=await Read(HttpMethod.Post,pos+"/pickup/preview",cashier,previewRequest);
            Assert.AreEqual(30m,preview.GetProperty("amount").GetDecimal());
            Assert.AreEqual(3m,preview.GetProperty("lines")[0].GetProperty("quantity").GetDecimal());
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesDelivery"));
            await Expect(HttpMethod.Post,pos+"/pickup/preview",cashier,HttpStatusCode.Forbidden,previewRequest with{Code=code.Replace("PICKUP:1:","PICKUP:2:")});
            await Expect(HttpMethod.Post,pos+"/pickup/preview",cashier,HttpStatusCode.BadRequest,previewRequest with{TerminalId=long.MaxValue});
            Assert.AreEqual(new StockBalance(7,0,7,21),await StockAsync(db,product));
            var redemption=new PosPickupInput(code,terminal);
            await Expect(HttpMethod.Post,pos+"/pickup/redeem",Viewer,HttpStatusCode.Forbidden,redemption);
            await Expect(HttpMethod.Post,pos+"/pickup/redeem",buyer,HttpStatusCode.Forbidden,redemption);
            await Expect(HttpMethod.Post,pos+"/pickup/redeem",cashier,HttpStatusCode.Forbidden,redemption with{Code=code.Replace("PICKUP:1:","PICKUP:2:")});
            await platform.ExecuteAsync("UPDATE dbo.Shop SET IsOpen=false WHERE Id=1");
            await Expect(HttpMethod.Post,pos+"/pickup/redeem",cashier,HttpStatusCode.Conflict,redemption);
            await platform.ExecuteAsync("UPDATE dbo.Shop SET IsOpen=true WHERE Id=1");
            var results=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>
                SendAsync(api,HttpMethod.Post,pos+"/pickup/redeem",cashier,redemption)));
            using var a=results[0];
            using var b=results[1];
            var winner=results.Single(response=>response.StatusCode==HttpStatusCode.OK);
            Assert.AreEqual(HttpStatusCode.Conflict,results.Single(response=>response!=winner).StatusCode);
            var receipt=(await winner.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("electronicToken").GetString();
            using var readReceipt=await api.PostAsJsonAsync(root+"/r/read",new{token=receipt},Ct);
            Assert.AreEqual(HttpStatusCode.OK,readReceipt.StatusCode,await readReceipt.Content.ReadAsStringAsync(Ct));
            var receiptData=await readReceipt.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.AreEqual(30m,receiptData.GetProperty("amount").GetDecimal());
            Assert.AreEqual("completed",(await Order(first)).GetProperty("pickupStatus").GetString());
            await Expect(HttpMethod.Post,pos+"/pickup/preview",cashier,HttpStatusCode.Conflict,previewRequest);
            await Expect(HttpMethod.Post,commerce+$"/pickup/{Id(first)}/cancel",buyer,HttpStatusCode.Conflict);
            Assert.AreEqual(new StockBalance(7,0,7,21),await StockAsync(db,product));
            Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesDelivery"));

            var canceled=await Checkout(1,10);
            Assert.AreEqual(9.90m,canceled.GetProperty("total").GetDecimal());
            var disputePath=commerce+$"/orders/{Id(canceled)}/dispute";
            var merchantDispute=root+$"/api/order-disputes/{Id(canceled)}";
            var review=root+$"/api/order-dispute-review/{Id(canceled)}";
            await Expect(HttpMethod.Post,disputePath,buyer,HttpStatusCode.Conflict,new{reason="数量争议"});
            await Pay(canceled);
            Assert.AreEqual(6m,(await StockAsync(db,product)).OnHand);
            var opened=await Read(HttpMethod.Post,disputePath,buyer,new{reason="数量争议"});
            Assert.AreEqual("open",opened.GetProperty("state").GetString());
            await Expect(HttpMethod.Get,disputePath,Viewer,HttpStatusCode.NotFound);
            await Expect(HttpMethod.Post,merchantDispute+"/evidence",OtherOwner,HttpStatusCode.Forbidden,
                new{requestId=Guid.NewGuid(),statement="非本店证据"});
            await Read(HttpMethod.Post,disputePath+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="客户提出本单数量有异议"});
            var evidence=new{requestId=Guid.NewGuid(),statement="店主提供本单备货记录"};
            await Read(HttpMethod.Post,merchantDispute+"/evidence",Owner,evidence);
            var withEvidence=await Read(HttpMethod.Post,merchantDispute+"/evidence",Owner,evidence);
            Assert.AreEqual(2,withEvidence.GetProperty("evidence").GetArrayLength());
            await Expect(HttpMethod.Post,review+"/decision",UnverifiedAdmin,HttpStatusCode.Forbidden,new{reason="同意退款",refundAmount=9.90m});
            await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@Admin,'Viewer')",new{Admin});
            await Expect(HttpMethod.Post,review+"/decision",Admin,HttpStatusCode.Forbidden,new{reason="同意退款",refundAmount=9.90m});
            await db.ExecuteAsync("UPDATE dbo.ShopStaff SET IsActive=false WHERE GlobalPersonId=@Admin",new{Admin});
            await Expect(HttpMethod.Post,review+"/decision",Admin,HttpStatusCode.Conflict,new{reason="超额",refundAmount=10m});
            var decision=await Read(HttpMethod.Post,review+"/decision",Admin,new{reason="未自提，同意原路退回",refundAmount=9.90m});
            Assert.AreEqual("awaiting-refund",decision.GetProperty("state").GetString());
            await Expect(HttpMethod.Post,review+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey=Guid.NewGuid()});
            await Read(HttpMethod.Post,commerce+$"/pickup/{Id(canceled)}/cancel",buyer);
            await Wait(async()=> (await Order(canceled)).GetProperty("pickupStatus").GetString()=="closed");
            await Read(HttpMethod.Post,commerce+$"/pickup/{Id(canceled)}/cancel",buyer);
            Assert.AreEqual(7m,(await StockAsync(db,product)).OnHand);
            var refundKey=await db.ExecuteScalarAsync<Guid>("""
                SELECT r.RefundKey FROM dbo.ShopRefund r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE o.ShopOrderKey=@id
                """,new{id=Id(canceled)});
            var completed=await Read(HttpMethod.Post,review+"/refund",Admin,new{refundKey});
            Assert.AreEqual("closed",completed.GetProperty("state").GetString());
            Assert.AreEqual(refundKey,completed.GetProperty("refundKey").GetGuid());
            TestContext.WriteLine($"DISPUTE\t{Id(canceled)}\t{opened.GetProperty("id").GetGuid()}\t{refundKey}\t9.90\tclosed");

            var expiring=await Checkout(1,coupon:"PICKUP10");
            Assert.AreEqual(9m,expiring.GetProperty("total").GetDecimal());
            await Pay(expiring);
            await db.ExecuteAsync("""
                UPDATE dbo.StorePickup p SET ExpiresAt=clock_timestamp()-interval '1 second'
                FROM dbo.ShopOrder o WHERE o.Id=p.OrderId AND o.ShopOrderKey=@id
                """,new{id=Id(expiring)});
            var commerceType=AppDomain.CurrentDomain.GetAssemblies()
                .Single(assembly=>assembly.GetName().Name=="PlatformAdmin.API").GetType("eShop.PlatformAdmin.API.HostedShopCommerce")!;
            var dispatch=commerceType.GetMethod("ProcessPickupRefundsAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
            await (Task)dispatch.Invoke(null,[db,gateway,Ct,null])!;
            await Wait(async()=>(await Order(expiring)).GetProperty("pickupStatus").GetString()=="closed");
            Assert.AreEqual(new StockBalance(7,0,7,21),await StockAsync(db,product));
            Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopRefund"));
            Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.InventoryLedger WHERE SourceType='SalesReturn'"));

            var fullRefundAlerts = (await Feed()).Where(row => row.GetProperty("requestId").GetGuid() == Id(canceled)
                && row.GetProperty("kind").GetString() == "refund-confirmed").ToArray();
            Assert.HasCount(1, fullRefundAlerts);
            Assert.AreEqual(refundKey, fullRefundAlerts.Single().GetProperty("eventKey").GetGuid());

            var orderDetail = commerce + $"/orders/{Id(first):D}";
            Assert.IsTrue((await Read(HttpMethod.Get, orderDetail, buyer)).GetProperty("canRepeatPurchase").GetBoolean());
            var repeat = orderDetail + "/repeat-purchase";
            var beforeRepeat = await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder");
            var current = await Read(HttpMethod.Get, repeat, buyer);
            Assert.AreEqual(Id(first), current.GetProperty("orderId").GetGuid());
            Assert.AreEqual(3, current.GetProperty("lines")[0].GetProperty("quantity").GetInt32());
            Assert.AreEqual(beforeRepeat, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
            await Read(HttpMethod.Post, repeat, buyer, new { confirmation = current.GetProperty("confirmation").GetString() });
            Assert.AreEqual(beforeRepeat, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
            var restored = await Read(HttpMethod.Get, commerce + "/cart", buyer);
            var second = await Read(HttpMethod.Post, commerce + "/checkout", buyer, new
            {
                requestId = Guid.NewGuid(), revision = restored.GetProperty("revision").GetInt64(),
                expectedTotal = restored.GetProperty("total").GetDecimal(),
                expectedQuote = restored.GetProperty("quote").GetString(),
                pickup = true, pickupEntryCode = secondEntry
            });
            Assert.AreNotEqual(Id(first), Id(second));
            Assert.AreEqual(beforeRepeat + 1, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
            Assert.AreEqual(0, second.GetProperty("paymentStatus").GetInt32());
            await Pay(second);
            var repeatedCode = (await Order(second)).GetProperty("pickupCode").GetString()!;
            await Read(HttpMethod.Post, pos + "/pickup/redeem", cashier, new PosPickupInput(repeatedCode, terminal));
            Assert.AreEqual("completed", (await Order(second)).GetProperty("pickupStatus").GetString());
            TestContext.WriteLine($"RETENTION_MAIN\t{workId}\t{Id(first)}\t{Id(second)}\t30.00\t30.00\tcompleted");

            var moved = await Checkout(1);
            await Pay(moved);
            var movedId = Id(moved);
            var movedCode = (await Order(moved)).GetProperty("pickupCode").GetString()!;
            var merchantPickup = root + $"/api/pickup-reschedules/{movedId:D}";
            var customerOrder = commerce + $"/orders/{movedId:D}";
            settings["PickupReschedule:Enabled"] = "true";
            var original = await Read(HttpMethod.Get, merchantPickup, Owner);
            var clock = DateTimeOffset.UtcNow;
            var startsAt = DateTimeOffset.FromUnixTimeSeconds(clock.ToUnixTimeSeconds() / 60 * 60).AddHours(1);
            var endsAt = startsAt.AddHours(1);
            var changeKey = Guid.NewGuid();
            var proposal = new { changeKey, startsAt, endsAt };
            await Expect(HttpMethod.Post, merchantPickup, buyer, HttpStatusCode.Forbidden, proposal);
            var pending = await Read(HttpMethod.Post, merchantPickup, Owner, proposal);
            Assert.AreEqual(original.GetProperty("startsAt").GetDateTime(), pending.GetProperty("startsAt").GetDateTime());
            await Read(HttpMethod.Post, pos + "/pickup/preview", cashier, new PosPickupInput(movedCode, terminal));
            var decisionRoute = customerOrder + "/pickup-reschedule";
            await Expect(HttpMethod.Post, decisionRoute, OtherOwner, HttpStatusCode.NotFound, new { changeKey, accepted = true });
            await Read(HttpMethod.Post, decisionRoute, buyer, new { changeKey, accepted = true });
            await Read(HttpMethod.Post, decisionRoute, buyer, new { changeKey, accepted = true });
            var customerSchedule = (await Read(HttpMethod.Get, customerOrder, buyer)).GetProperty("pickupSchedule");
            Assert.AreEqual(startsAt.UtcDateTime, customerSchedule.GetProperty("startsAt").GetDateTime());
            Assert.AreEqual(endsAt.UtcDateTime, customerSchedule.GetProperty("endsAt").GetDateTime());
            Assert.AreEqual(original.GetProperty("endsAt").GetDateTime(),
                customerSchedule.GetProperty("changes")[0].GetProperty("previousEndsAt").GetDateTime());
            await Expect(HttpMethod.Post, pos + "/pickup/preview", cashier, HttpStatusCode.Conflict, new PosPickupInput(movedCode, terminal));
            await Expect(HttpMethod.Post, pos + "/pickup/redeem", cashier, HttpStatusCode.Conflict, new PosPickupInput(movedCode, terminal));
            Assert.AreEqual(1, (await Feed()).Count(row => row.GetProperty("kind").GetString() == "pickup-reschedule-confirmed" &&
                row.GetProperty("requestId").GetGuid() == movedId));
            TestContext.WriteLine($"PICKUP_POS\t{movedId}\t{changeKey}\t{original.GetProperty("endsAt").GetDateTime():O}\t{startsAt:O}\t{endsAt:O}\tearly-blocked");

            Console.WriteLine("Pickup: initial 10, reserved 3, paid 7 on hand, redeem 7, cancel and expiry each restored 1, final 7/0/7.");
            Console.WriteLine("Electronic receipt: paid pickup CNY 30.00, single delivery, two refunds and two stock-return ledger entries.");

            async Task<JsonElement> Checkout(int quantity,long points=0,string? coupon=null)
            {
                var cart=await Read(HttpMethod.Get,commerce+"/cart",buyer);
                for(var count=1;count<=quantity;count++)
                {
                    var match=await Read(HttpMethod.Post,commerce+"/pickup/product",buyer,new{entryCode=secondEntry,barcode});
                    cart=await Read(HttpMethod.Put,commerce+"/cart",buyer,
                        new{productId=match.GetProperty("productId").GetInt32(),quantity=count,expectedRevision=cart.GetProperty("revision").GetInt64()});
                }
                if(coupon is not null)
                    cart=await Read(HttpMethod.Put,commerce+"/cart/coupon",buyer,new{code=coupon,expectedRevision=cart.GetProperty("revision").GetInt64()});
                var request=new{requestId=Guid.NewGuid(),revision=cart.GetProperty("revision").GetInt64(),
                    expectedTotal=cart.GetProperty("total").GetDecimal()-points/100m,
                    expectedQuote=cart.GetProperty("quote").GetString(),redeemPoints=points,pickup=true,pickupEntryCode=secondEntry};
                await Expect(HttpMethod.Post,commerce+"/checkout",buyer,HttpStatusCode.Forbidden,
                    new{request.requestId,request.revision,request.expectedTotal,pickup=true});
                return await Read(HttpMethod.Post,commerce+"/checkout",buyer,request);
            }

            async Task Pay(JsonElement order)
            {
                var url=order.GetProperty("payUrl").GetString()!;
                var page=await pay.GetStringAsync(url,Ct);
                var token=Regex.Match(page,"name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
                Assert.IsFalse(string.IsNullOrWhiteSpace(token));
                using var form=new FormUrlEncodedContent(new Dictionary<string,string>{
                    ["__RequestVerificationToken"]=WebUtility.HtmlDecode(token),["outcome"]="success",["delay"]="0",["copies"]="2"
                });
                using var confirmed=await pay.PostAsync(url+"/confirm",form,Ct);
                Assert.AreEqual(HttpStatusCode.Redirect,confirmed.StatusCode,await confirmed.Content.ReadAsStringAsync(Ct));
                await Wait(async()=>(await Order(order)).GetProperty("pickupStatus").GetString()=="ready");
            }

            async Task<JsonElement> Order(JsonElement order)=>
                (await Read(HttpMethod.Get,commerce+"/orders",buyer)).EnumerateArray().Single(item=>Id(item)==Id(order));
        }
        finally
        {
            if(!process.HasExited)process.Kill();
            await process.WaitForExitAsync(Ct);
            Console.WriteLine(await stdout);
            Console.WriteLine(await stderr);
        }


        async Task<JsonElement> Work() => (await Read(HttpMethod.Get, customerService, buyer))
            .GetProperty("districts")[0].GetProperty("work")[0];

        async Task<JsonElement[]> Feed() => (await Read(HttpMethod.Get, reminderFeed, buyer))
            .GetProperty("items").EnumerateArray().ToArray();

        async Task DistrictCommand(Guid actor, string action, object values)
        {
            var fields = JsonSerializer.SerializeToElement(values).EnumerateObject()
                .ToDictionary(field => field.Name, field => (object?)field.Value);
            fields["action"] = action;
            fields["version"] = version;
            fields["text"] = "隔离验收";
            var result = await Read(HttpMethod.Post, community + $"/districts/{district:D}/commands", actor, fields);
            version = result.GetProperty("version").GetInt64();
        }
        async Task<JsonElement> Read(HttpMethod method,string route,Guid actor,object? input=null,string? requestKey=null)
        {
            using var response=await SendAsync(api,method,route,actor,input,requestKey);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Expect(HttpMethod method,string route,Guid actor,HttpStatusCode status,object? input=null)
        {
            using var response=await SendAsync(api,method,route,actor,input);
            Assert.AreEqual(status,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
        }
        static Guid Id(JsonElement order)=>order.GetProperty("requestId").GetGuid();
        async Task Wait(Func<Task<bool>> condition)
        {
            var until=DateTime.UtcNow.AddSeconds(15);
            while(!await condition())
            {
                Assert.IsTrue(DateTime.UtcNow<until,"Timed out waiting for pickup event.");
                await Task.Delay(120,Ct);
            }
        }
    });
}
