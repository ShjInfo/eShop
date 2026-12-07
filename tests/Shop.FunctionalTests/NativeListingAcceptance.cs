#if ESHOP_LISTING_ACCEPTANCE
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views.Development;

internal static partial class NativeListingAcceptance
{
    private static string ConfigPath => Path.Combine(FileSystem.AppDataDirectory, "listing-fixture.txt");
    internal static bool Enabled =>
#if ANDROID
        File.Exists(ConfigPath);
#else
        Environment.GetEnvironmentVariable("ESHOP_LISTING_NATIVE_CONFIG") is not null;
#endif

    internal static Window Create()
    {
#if ANDROID
        var configuration = File.ReadAllLines(ConfigPath);
        var evidence = Path.Combine(FileSystem.AppDataDirectory, "listing-evidence");
#else
        var configuration = File.ReadAllLines(Environment.GetEnvironmentVariable("ESHOP_LISTING_NATIVE_CONFIG"));
        var evidence = Environment.GetEnvironmentVariable("ESHOP_LISTING_NATIVE_OUTPUT");
#endif
        var endpoint = new Uri(configuration[0]);
        if (endpoint.Scheme != "http" || endpoint.Host != "127.0.0.1" || endpoint.Port < 1024)
            throw new InvalidOperationException("The acceptance build only connects to the private loopback fixture.");
        if (configuration[2] == "pickup-reschedule") return CreatePickupRescheduleProbe(evidence);
        if (configuration[2] == "retention-journey") return CreateRetentionJourneyProbe(evidence);
        if (configuration[2] == "repeat-purchase") return CreateRepeatPurchaseProbe(evidence);
        if (configuration[2] == "platform-consumption") return CreatePlatformConsumptionProbe(evidence);
        if (configuration[2] == "trade-reminders") return CreateTradeReminderProbe(evidence);
        if (configuration[2] == "customer-community-service") return CreateCustomerCommunityServiceProbe(evidence);
        if(configuration[2]=="native-order-witness")return CreateNativeOrderWitnessDriver(endpoint,configuration,evidence);
        if (configuration[2].StartsWith("order-witness-entry|",StringComparison.Ordinal))
            return CreateOrderWitnessEntryProbe(configuration[2].Split('|'),evidence);
        if (configuration[2] == "rental-witness")
        {
#if ANDROID
            Android.Webkit.WebView.SetWebContentsDebuggingEnabled(true);
#endif
            var rental = new WebView();
            var start = new UrlWebViewSource { Url = new Uri(endpoint, "/fixture/ready").AbsoluteUri };
#if WINDOWS
            rental.Loaded += async (_, _) =>
            {
                try
                {
                    if (rental.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.WebView2 native)
                        throw new InvalidOperationException("The Windows acceptance page requires WebView2.");
                    if (!int.TryParse(Environment.GetEnvironmentVariable("ESHOP_RENTAL_WEBVIEW_DEBUG_PORT"), out var port))
                        throw new InvalidOperationException("The Windows acceptance page requires its loopback debug port.");
                    var options = new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions
                    {
                        AdditionalBrowserArguments = $"--remote-debugging-port={port} --remote-debugging-address=127.0.0.1"
                    };
                    var environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateWithOptionsAsync(
                        null, Path.Combine(evidence, "webview-data"), options);
                    await native.EnsureCoreWebView2Async(environment);
                    rental.Source = start;
                }
                catch (Exception error)
                {
                    await File.WriteAllTextAsync(Path.Combine(evidence, "webview-startup.txt"), error.ToString());
                }
            };
#else
            rental.Source = start;
#endif
            rental.Navigating += (_, args) =>
            {
                if (!Uri.TryCreate(args.Url, UriKind.Absolute, out var destination) || destination.Scheme != "http" ||
                    destination.Host != endpoint.Host || destination.Port != endpoint.Port)
                    args.Cancel = true;
            };
            return new Window(new ContentPage { Content = rental }) { Title = "街商汇 · 隔离音响租用验收" };
        }
        var client = new HttpClient(new FixtureTransport(endpoint, configuration[1])) { Timeout = TimeSpan.FromSeconds(20) };
        var mock = new IdentityMockService();
        mock.SignInAsync().GetAwaiter().GetResult();
        var service = new ShopRegistrationService(client, new SettingsService(), mock);
        var editor = new ShopListingTemplatesPage(1, service);
        var navigation = new NavigationPage(editor);
        var window = new Window(navigation) { Title = "街商汇 · 隔离商品模板验收" };
#if WINDOWS
        window.Width = 980;
        window.Height = 900;
#endif
        var started = false;
        editor.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            Directory.CreateDirectory(evidence);
            try
            {
                if (configuration[2].StartsWith("information|", StringComparison.Ordinal))
                    await RunInformationAsync(navigation, endpoint, configuration[1], configuration[2].Split('|'), evidence);
                else if (configuration[2].StartsWith("fulfillment|", StringComparison.Ordinal))
                    await RunFulfillmentAsync(navigation, endpoint, configuration[1], configuration[2].Split('|'), evidence);
                else
                    await RunAsync(navigation, editor, service, endpoint, configuration.Skip(2), evidence);
            }
            catch (Exception e) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), e.ToString()); }
        };
        return window;
    }

    private static async Task RunFulfillmentAsync(NavigationPage navigation, Uri endpoint, string workerToken, string[] input, string evidence)
    {
        var (code, normal, missing) = (input[1], Guid.Parse(input[2]), Guid.Parse(input[3]));
        var document = code == "S20";
        var photo = Convert.FromBase64String(input[5]);
        var timed = input.Length > 6 && input[6].Length > 0
            ? JsonNode.Parse(Convert.FromBase64String(input[6])) : null;
        using var seller = new HttpClient(new FixtureTransport(endpoint, timed?["workerToken"]?.GetValue<string>() ?? workerToken, fulfillment:true)) { BaseAddress = endpoint };
        using var buyer = new HttpClient(new FixtureTransport(endpoint, input[4], fulfillment:true)) { BaseAddress = endpoint };
        var folder = Path.Combine(evidence, code);
        Directory.CreateDirectory(folder);
        if (timed is null)
        {
            await WalkAsync(normal, false);
            await WalkAsync(missing, true);
        }
        else
        {
            if (timed["transcriptPurchase"]?.GetValue<bool>()==true) await WalkTranscriptPurchaseAsync(timed);
            else if (code == "S21") await WalkCareAsync(timed);
            else if (code == "S27") await WalkBoardingAsync(timed);
            if (timed["afterSale"]?.GetValue<bool>() == true) await WalkAfterSaleAsync(timed);
        }
        await File.WriteAllTextAsync(Path.Combine(evidence, "receipts.tsv"), $"{code}\t{normal:D}\t{missing:D}\n");
        await File.WriteAllTextAsync(Path.Combine(evidence, "done.txt"), "PASS");

        async Task WalkTranscriptPurchaseAsync(JsonNode caseData)
        {
            var draft=caseData["draftKey"]!.GetValue<Guid>();
            var identity=new IdentityMockService();
            await identity.SignInAsync();
            var shop=new ShopRegistrationService(buyer,new SettingsService(),identity);
            var intake=new TranscriptIntakePage(shop,1,draft);
            var wav=TestWave();
            var invalid=(byte[])wav.Clone();
            invalid[34]=16;
            var selection=invalid;
            intake.FixtureFilePicker=_=>Task.FromResult<(string Name,byte[] Bytes)?>(("synthetic.wav",selection));
            intake.FixtureCashier=async uri=>
            {
                var expected=new Uri(caseData["gateway"]!.GetValue<string>());
                if(!uri.IsLoopback || uri.Authority!=expected.Authority || !uri.AbsolutePath.StartsWith("/pay/",StringComparison.Ordinal))
                    throw new InvalidOperationException("收银台链接未指向本次隔离支付。");
                using var testCashier=new HttpClient(new SocketsHttpHandler {UseProxy=false});
                var html=await testCashier.GetStringAsync(uri);
                if(!html.Contains("value=\"success\"",StringComparison.Ordinal))
                    throw new InvalidOperationException("模拟收银台未等待客户确认付款。");
                await AdvanceAsync(caseData,caseData["paidSignal"]!);
                return true;
            };
            await navigation.PushAsync(intake);
            await WaitAsync(()=>!intake.Busy && Elements(intake).OfType<Button>().Any(item=>item.AutomationId=="transcript-pick"),"上传入口未加载。");
            await Click(intake,"transcript-pick");
            Elements(intake).OfType<Editor>().Single(item=>item.AutomationId=="transcript-scope").Text=caseData["scope"]!.GetValue<string>();
            Elements(intake).OfType<CheckBox>().Single(item=>item.AutomationId=="transcript-consent").IsChecked=true;
            await Click(intake,"transcript-upload",expectError:true);
            if(intake.Failure?.Contains("8 kHz",StringComparison.Ordinal)!=true)
                throw new InvalidOperationException("伪装为 WAV 的不支持编码未显示后端拦截。");
            await SaveScreenAsync(Path.Combine(folder,"01-format-rejected.png"),500);
            selection=wav;
            await Click(intake,"transcript-pick");
            await Click(intake,"transcript-upload");
            if(intake.Current?.AudioSeconds!=125) throw new InvalidOperationException("测量时长应为 125 秒。");
            for(var i=0;i<100 && intake.Current?.QuoteKey is null;i++)
            {
                await Task.Delay(500);
                await Click(intake,"transcript-refresh");
            }
            if(intake.Current is not { Total:26.04m, Approved:false })
                throw new InvalidOperationException("分批报价未显示 26.04 元。");
            await SaveScreenAsync(Path.Combine(folder,"02-quote.png"),500);
            await Click(intake,"transcript-approve");
            if(intake.Current is not { Approved:true, OrderKey:null }) throw new InvalidOperationException("确认报价不应发起付款。");
            await SaveScreenAsync(Path.Combine(folder,"03-approved.png"),500);
            await Click(intake,"transcript-checkout");
            if(intake.Current?.OrderKey is null) throw new InvalidOperationException("未创建待付款订单。");
            await SaveScreenAsync(Path.Combine(folder,"04-awaiting-payment.png"),500);
            await Click(intake,"transcript-cashier");
            await SaveScreenAsync(Path.Combine(folder,"05-mock-cashier.png"),500);
            ((IButton)Elements(intake).OfType<Button>().Single(item=>item.AutomationId=="transcript-after-sale")).Clicked();
            await WaitAsync(()=>navigation.CurrentPage is OrderAfterSalePage page && !page.Busy && page.Current is not null,"订单售后未加载。");
            var result=(OrderAfterSalePage)navigation.CurrentPage;
            for(var i=0;i<100 && (result.Current?.RefundedAt is null || result.Current?.TranscriptSource?.PurgedAt is null);i++)
            {
                await Task.Delay(500);
                await Click(result,"after-sale-refresh");
            }
            if(result.Current is not { Paid:26.04m,ApprovedRefund:21.87m,RefundedAt:not null,TranscriptSource:{ Seconds:125,PurgedAt:not null } })
                throw new InvalidOperationException("原录音已清理与原路退款未同时显示。");
            var status=Elements(result).OfType<Label>().Single(item=>item.AutomationId=="transcript-source-status");
            await ((ScrollView)result.Content).ScrollToAsync(status,ScrollToPosition.Center,false);
            await SaveScreenAsync(Path.Combine(folder,"06-refund-and-expiry.png"),500);
            var retained=result.Current.Lines.Single(line=>line.Accepted);
            ((IButton)Elements(result).OfType<Button>().Single(item=>item.AutomationId==$"transcript-delivery-{retained.Key:D}")).Clicked();
            await WaitAsync(()=>navigation.CurrentPage?.Title=="已验收转写稿" || result.Failure is not null,"转写稿未加载。");
            if (result.Failure is { } error) throw new InvalidOperationException(error);
            var text=Elements(navigation.CurrentPage).OfType<Label>().Single(item=>item.AutomationId=="transcript-delivery-text").Text;
            if(!text.Contains("00:00–00:20",StringComparison.Ordinal)) throw new InvalidOperationException("已验收首批转写稿未读取。");
            await SaveScreenAsync(Path.Combine(folder,"07-retained-transcript.png"),500);

            static async Task Click(ContentPage page,string id,bool expectError=false)
            {
                ((IButton)Elements(page).OfType<Button>().Single(item=>item.AutomationId==id)).Clicked();
                await WaitAsync(()=>page is TranscriptIntakePage inputPage ? !inputPage.Busy : !((OrderAfterSalePage)page).Busy,"录音操作未完成。");
                var problem=page is TranscriptIntakePage upload ? upload.Failure : ((OrderAfterSalePage)page).Failure;
                if(problem is not null && !expectError) throw new InvalidOperationException(problem);
            }

            static byte[] TestWave()
            {
                using var stream=new MemoryStream();
                using var writer=new BinaryWriter(stream);
                writer.Write("RIFF"u8); writer.Write(1000036); writer.Write("WAVEfmt "u8); writer.Write(16);
                writer.Write((short)1); writer.Write((short)1); writer.Write(8000); writer.Write(8000);
                writer.Write((short)1); writer.Write((short)8); writer.Write("data"u8); writer.Write(1000000);
                var samples=new byte[1000000];
                Array.Fill(samples,(byte)128);
                writer.Write(samples);
                return stream.ToArray();
            }
        }

        async Task WalkCareAsync(JsonNode caseData)
        {
            var line = caseData["line"]!.GetValue<Guid>();
            var sensitiveId = $"visit-sensitive-{line:D}";
            var accessId = $"visit-access-{line:D}";
            var worker = await OpenAsync(normal, true);
            if (Elements(worker).Any(item => item is Button button && button.AutomationId == accessId))
                throw new InvalidOperationException("授权开始前可查看地址。");
            await navigation.PopAsync();
            var customer = await OpenAsync(normal, false);
            if (customer.Current!.AuthorizationConfirmedAt is null) throw new InvalidOperationException("缺少客户授权记录。");
            await SaveScreenAsync(Path.Combine(folder, "01-customer.png"), 500);
            await navigation.PopAsync();
            await SetClockAsync("startsAt");
            worker = await OpenAsync(normal, true);
            await ClickAsync(worker, accessId);
            var label = Elements(worker).OfType<Label>().Single(item => item.AutomationId == sensitiveId);
            if (!label.Text.Contains(caseData["address"]!.GetValue<string>(), StringComparison.Ordinal) ||
                !label.Text.Contains(caseData["keyReference"]!.GetValue<Guid>().ToString("D"), StringComparison.Ordinal))
                throw new InvalidOperationException("限时显示的模拟地址或钥匙编号有误。");
            await SaveScreenAsync(Path.Combine(folder, "02-worker.png"), 500);
            await ActAsync(worker, FulfillmentAction.Handoff, line);
            await navigation.PopAsync();
            customer = await OpenAsync(normal, false);
            await ActAsync(customer, FulfillmentAction.Confirm, line);
            await navigation.PopAsync();
            worker = await OpenAsync(normal, true);
            await ActAsync(worker, FulfillmentAction.Work, line);
            await navigation.PopAsync();
            await SetClockAsync("endsAt");
            worker = await OpenAsync(normal, true);
            if (Elements(worker).Any(item => item is Button button && button.AutomationId == accessId))
                throw new InvalidOperationException("授权结束后仍可查看地址。");
            Elements(worker).OfType<Editor>().Single(item => item.AutomationId == $"fulfillment-report-{line:D}").Text = "模拟喂食、补水和猫砂检查";
            await ActAsync(worker, FulfillmentAction.Report, line);
            await navigation.PopAsync();
            customer = await OpenAsync(normal, false);
            await SaveScreenAsync(Path.Combine(folder, "03-accept.png"), 500);
            await ActAsync(customer, FulfillmentAction.Accept, line);
            if (ServiceFulfillment.Steps(customer.Current!, false).Any(step => step.Action == FulfillmentAction.Settle))
                throw new InvalidOperationException("漏访订单出现结算按钮。");
            await SaveScreenAsync(Path.Combine(folder, "04-missing.png"), 500);
            await navigation.PopAsync();

            Task SetClockAsync(string property) => AdvanceAsync(caseData, caseData[property]!);
        }

        async Task WalkBoardingAsync(JsonNode caseData)
        {
            var customer = await OpenAsync(normal, false);
            Fill(customer, FulfillmentAction.BoardAuthorize, null, ("pet", caseData["pet"]!.GetValue<string>()),
                ("scope", "四天按本单照护小型犬，归还时核对原状与随身用品。"));
            await ActAsync(customer, FulfillmentAction.BoardAuthorize);
            await SaveScreenAsync(Path.Combine(folder, "01-customer.png"), 500);
            await navigation.PopAsync();
            await AdvanceAsync(caseData, caseData["intakeAt"]!);
            var worker = await OpenAsync(normal, true);
            Fill(worker, FulfillmentAction.BoardIntake, null,
                ("condition", "模拟接管：核对耳部原有小缺口和随身用品。"));
            await ActAsync(worker, FulfillmentAction.BoardIntake);
            await navigation.PopAsync();
            customer = await OpenAsync(normal, false);
            await ClickAsync(customer, "boarding-intake-photo");
            await SaveScreenAsync(Path.Combine(folder, "02-worker.png"), 500);
            await ActAsync(customer, FulfillmentAction.BoardConfirmIntake);
            await navigation.PopAsync();
            foreach (var day in caseData["days"]!.AsArray())
            {
                var line = day!["lineKey"]!.GetValue<Guid>();
                await AdvanceAsync(caseData, day["endsAt"]!);
                worker = await OpenAsync(normal, true);
                Fill(worker, FulfillmentAction.BoardDay, line, ("feeding", "定量喂食与补水"),
                    ("care", "清洁并观察活动"), ("condition", "状态平稳"), ("evidence", Guid.NewGuid().ToString("D")));
                await ActAsync(worker, FulfillmentAction.BoardDay, line);
                await navigation.PopAsync();
                customer = await OpenAsync(normal, false);
                await ActAsync(customer, FulfillmentAction.Accept, line);
                await SaveScreenAsync(Path.Combine(folder, "03-accept.png"), 500);
                await navigation.PopAsync();
            }
            if (caseData["pickupToken"] is not null)
            {
                await WalkDelegatedPickupAsync(caseData);
                return;
            }
            await OfferReturnAsync();
            customer = await OpenAsync(normal, false);
            if (ServiceFulfillment.Steps(customer.Current!, false).Any(step => step.Action == FulfillmentAction.Settle))
                throw new InvalidOperationException("归还未签收时不应出现结算入口。");
            await ActAsync(customer, FulfillmentAction.BoardConfirmReturn);
            if (customer.Current!.Boarding?.ReturnConfirmed != true)
                throw new InvalidOperationException("未显示客户归还签收。");
            await SaveScreenAsync(Path.Combine(folder, "04-missing.png"), 500);
            await navigation.PopAsync();
        }

        async Task WalkAfterSaleAsync(JsonNode caseData)
        {
            var foodPickup=code is "G08" or "G09";
            var noodle=code=="G10";
            var dumpling=code=="G11";
            var shortDumplings=dumpling && caseData["shortDumplings"]!.GetValue<bool>();
            var counterHandoff=noodle||dumpling;
            var cleaning=code=="S19";
            var laundry=code=="S29";
            var deliveryService=code is "S30" or "S31" or "S32";
            var fixedInspection=code=="S28";
            var squareMeters=cleaning && caseData["unit"]!.GetValue<string>()=="平方米";
            var perUnit=cleaning && caseData["unit"]!.GetValue<string>()=="台";
            var care=code=="S21";
            var transcript=code=="S22";
            var inspection=code=="S23";
            var garden=code=="S24";
            var maintenance=code=="S26";
            var showLines=garden||maintenance||transcript||cleaning||foodPickup||laundry||deliveryService;
            var timedReview=care||document||inspection||showLines||counterHandoff||fixedInspection;
            var refund=code switch { "G08"=>18m,"G09"=>4m,"G10"=>26m,"G11"=>shortDumplings?5.05m:19.99m,"S19" or "S29" or "S30" or "S31" or "S32"=>caseData["amount"]!.GetValue<decimal>(),"S20"=>100m,"S21"=>45m,"S22"=>25m,"S23" or "S28"=>60m,"S24"=>200.01m,"S26"=>90m,_=>160.02m };
            using var reviewer = new HttpClient(new FixtureTransport(endpoint, caseData["reviewerToken"]!.GetValue<string>(),
                fulfillment:true)) { BaseAddress = endpoint };
            using var merchantAccess = new HttpClient(new FixtureTransport(endpoint, workerToken, fulfillment:true)) { BaseAddress=endpoint };
            (string Path, JsonObject Body)? decisionRequest = null;
            (string Path, JsonObject Body)? closureRequest = null;
            decimal? expiredFreeze=null;
            int? expiredSettlementStatus=null;
            int? blockedPickupDuringDispute=null;
            int? blockedSettlementDuringDispute=null;
            int? blockedDecisionBeforeBothEvidence=null;
            int? blockedUnearnedDecision=null;
            Guid? repeatedRefusalCase=null;
            decimal? refusalFreeze=null;
            if (caseData["maintenanceMonths"]?.GetValue<bool>()==true)
            {
                var customerPage=await OpenCustomerOrderAsync();
                await Report(customerPage,"冷藏柜旧月","上月最后一分钟发现报警。");
                await Shot(customerPage,"maintenance-report","01-prior-fault.png");
                await Click(customerPage,"maintenance-approve");
                if(customerPage.Current?.Maintenance?.Renewal is not { ApprovedAt:not null, OrderKey:null, Paid:0m })
                    throw new InvalidOperationException("确认报价后不得自动创建已付续单。");
                await Shot(customerPage,"maintenance-renewal-status","02-renewal-approved.png");
                await Click(customerPage,"maintenance-checkout");
                if(customerPage.Current?.Maintenance?.Renewal is not { OrderKey:{ } nextOrder, Paid:0m })
                    throw new InvalidOperationException("续单应单独等待付款。");
                await Shot(customerPage,"maintenance-renewal-status","03-renewal-unpaid.png");
                await AdvanceAsync(caseData,caseData["previousDue"]!);
                for(var i=0;i<60 && (customerPage.Current?.RefundedAt is null ||
                    customerPage.Current?.Maintenance?.Renewal?.Paid!=180m);i++)
                {
                    await Task.Delay(500);
                    await Click(customerPage,"after-sale-refresh");
                }
                if(customerPage.Current is not { ApprovedRefund:90m, RefundedAt:not null } ||
                    customerPage.Current.Maintenance?.Renewal?.Paid!=180m)
                    throw new InvalidOperationException("上月退款或下月付款凭据未完成。");
                await Shot(customerPage,"after-sale-funds","04-prior-refund.png");
                await navigation.PopAsync();
                await navigation.PopAsync();
                await AdvanceAsync(caseData,caseData["respondPreviousAt"]!);
                var oldMerchant=await OpenAfterSaleAsync(merchantAccess,OrderAfterSaleRole.Merchant);
                await Respond(oldMerchant);
                if(oldMerchant.Current?.Maintenance?.Faults.Single() is not { Status:"RespondedOnTime", ElapsedSeconds:1860 })
                    throw new InvalidOperationException("跨月首响计时应停在 31 分钟。");
                await navigation.PopAsync();

                var month=DateTimeOffset.Parse(caseData["previousDue"]!.GetValue<string>(),System.Globalization.CultureInfo.InvariantCulture);
                await AdvanceAsync(caseData,JsonValue.Create(month.AddMinutes(1).ToString("O"))!);
                customerPage=await OpenCustomerOrderAsync(nextOrder);
                await Report(customerPage,"冷藏柜续单月","下月设备间歇报警。");
                await navigation.PopAsync();
                await navigation.PopAsync();
                await AdvanceAsync(caseData,caseData["respondNextAt"]!);
                var nextMerchant=await OpenAfterSaleAsync(merchantAccess,OrderAfterSaleRole.Merchant,nextOrder);
                if(nextMerchant.Current?.Maintenance?.Faults.Single().Status!="Overdue")
                    throw new InvalidOperationException("截止后未响应的报修应显示已超时。");
                var ticket=await Respond(nextMerchant);
                await Shot(nextMerchant,$"maintenance-status-{ticket:D}","05-merchant-response.png");
                await navigation.PopAsync();
                customerPage=await OpenCustomerOrderAsync(nextOrder);
                if(customerPage.Current?.Maintenance?.Faults.Single() is not
                    { Status:"RespondedLate", ElapsedSeconds:18000, OverdueSeconds:3600, OverdueRecordedAt:not null })
                    throw new InvalidOperationException("应显示 5 小时首响、超时 1 小时及留痕。");
                await Shot(customerPage,$"maintenance-status-{ticket:D}","06-response-and-overdue.png");
                await navigation.PopAsync();
                await navigation.PopAsync();
                return;

                static async Task Report(OrderAfterSalePage page,string equipment,string description)
                {
                    Elements(page).OfType<Entry>().Single(item=>item.AutomationId=="maintenance-equipment").Text=equipment;
                    Elements(page).OfType<Editor>().Single(item=>item.AutomationId=="maintenance-description").Text=description;
                    await Click(page,"maintenance-report");
                }

                static async Task<Guid> Respond(OrderAfterSalePage page)
                {
                    var key=page.Current!.Maintenance!.Faults.Single().FaultKey;
                    Elements(page).OfType<Editor>().Single(item=>item.AutomationId==$"maintenance-response-{key:D}").Text=
                        "指导门店先停用设备，检查报警提示和供电。";
                    await Click(page,$"maintenance-respond-{key:D}");
                    return key;
                }

                static async Task Click(OrderAfterSalePage page,string id)
                {
                    ((IButton)Elements(page).OfType<Button>().Single(item=>item.AutomationId==id)).Clicked();
                    await WaitAsync(()=>!page.Busy,"巡检操作未完成。");
                    if(page.Failure is { } problem) throw new InvalidOperationException(problem);
                }

                async Task Shot(OrderAfterSalePage page,string id,string filename)
                {
                    var anchor=Elements(page).OfType<View>().Single(item=>item.AutomationId==id);
                    await ((ScrollView)page.Content).ScrollToAsync(anchor,ScrollToPosition.Center,false);
                    await SaveScreenAsync(Path.Combine(folder,filename),500);
                }
            }
            if (caseData["gardenTermination"]?.GetValue<bool>()==true)
            {
                var customerPage=await OpenCustomerOrderAsync();
                if (customerPage.Current?.GardenTermination is not null)
                    throw new InvalidOperationException("客户确认入口早于商家发出提议。");
                await navigation.PopAsync();
                await navigation.PopAsync();

                var merchantPage=await OpenAfterSaleAsync(merchantAccess,OrderAfterSaleRole.Merchant);
                var proposal=merchantPage.Current?.GardenTermination;
                if (proposal is not { CanPropose:true, RefundAmount:200.01m } ||
                    proposal.Retained.Length!=2 || proposal.Released.Length!=2)
                    throw new InvalidOperationException("商家未看到按成交分摊生成的两份保留和待取消档期。");
                Elements(merchantPage).OfType<Editor>().Single(item=>item.AutomationId=="garden-termination-reason").Text=
                    "双方约定保留两次已验收养护，取消剩余两次。";
                await GardenClick(merchantPage,"garden-termination-propose");
                if (merchantPage.Current?.GardenTermination?.Status!="Pending")
                    throw new InvalidOperationException("没有生成待客户确认的解约凭据。");
                await GardenShot(merchantPage,"01-merchant-proposal.png");
                await navigation.PopAsync();

                customerPage=await OpenCustomerOrderAsync();
                var pending=customerPage.Current?.GardenTermination;
                if (pending is not { CanDecide:true, RefundAmount:200.01m, AgreementKey:{ } key } ||
                    pending.Retained.Length!=2 || pending.Released.Length!=2 ||
                    !pending.Released.Select(slot=>slot.LineKey).ToHashSet().SetEquals(
                        caseData["released"]!.AsArray().Select(line=>line!.GetValue<Guid>())))
                    throw new InvalidOperationException("客户待确认页面上的解约档期或退款金额有误。");
                using var outsider=new HttpClient(new FixtureTransport(endpoint,caseData["outsiderToken"]!.GetValue<string>(),commerce:true))
                    {BaseAddress=endpoint};
                var quote=caseData["repeatQuote"]!.GetValue<Guid>();
                using var blocked=await outsider.PostAsJsonAsync($"api/hosted-shops/1/commerce/occasion-quotes/{quote:D}/checkout",
                    new{requestId=caseData["repeatOrder"]!.GetValue<Guid>(),expectedTotal=888m});
                if (blocked.StatusCode!=System.Net.HttpStatusCode.Conflict)
                    throw new InvalidOperationException("客户尚未确认时已能抢占原档期。");
                await GardenShot(customerPage,"02-customer-confirmation.png");
                await GardenClick(customerPage,"garden-termination-accept");
                var replay=OrderAfterSale.Command(1,normal,OrderAfterSaleRole.Buyer,OrderAfterSaleAction.AcceptGardenTermination,
                    null,key,expectedRefund:200.01m);
                await WriteAsync(buyer,replay.Path,replay.Body,CancellationToken.None);
                for(var attempt=0;attempt<20 && customerPage.Current?.GardenTermination?.RefundedAt is null;attempt++)
                {
                    await Task.Delay(500);
                    await GardenClick(customerPage,"after-sale-refresh");
                }
                var terminationResult=customerPage.Current?.GardenTermination;
                if (terminationResult is not { Status:"Accepted", RefundedAt:not null, RefundKey:not null, CanDecide:false, RefundAmount:200.01m } ||
                    terminationResult.AgreementKey!=key)
                    throw new InvalidOperationException("重复确认后未显示原解约与原路退款记录。");
                await GardenShot(customerPage,"03-refund.png");
                await navigation.PopAsync();
                await navigation.PopAsync();
                return;

                static async Task GardenClick(OrderAfterSalePage page,string id)
                {
                    ((IButton)Elements(page).OfType<Button>().Single(button=>button.AutomationId==id)).Clicked();
                    await WaitAsync(()=>!page.Busy,"解约操作未完成。");
                    if (page.Failure is { } error) throw new InvalidOperationException(error);
                }

                async Task GardenShot(OrderAfterSalePage page,string filename)
                {
                    var status=Elements(page).OfType<Label>().Single(label=>label.AutomationId=="garden-termination-status");
                    await ((ScrollView)page.Content).ScrollToAsync(status,ScrollToPosition.Start,false);
                    await SaveScreenAsync(Path.Combine(folder,filename),500);
                }
            }
            if(care) await AdvanceAsync(caseData,caseData["missedAt"]!);
            if(document||inspection)
            {
                var delivery=await OpenAsync(normal,false);
                if(ServiceFulfillment.Steps(delivery.Current!,false).Any(step=>step.Action==FulfillmentAction.Settle))
                    throw new InvalidOperationException("未完全履约的订单出现了结算入口。");
                if(document)
                {
                    if(delivery.Current?.ReceiptKey is not null) throw new InvalidOperationException("缺回执样单已出现回执。");
                    await ClickAsync(delivery,"fulfillment-material");
                }
                else if(delivery.Current!.Lines.Count(line=>line.Accepted)!=1)
                    throw new InvalidOperationException("本单须仅验收入口灯箱点位。");
                await SaveScreenAsync(Path.Combine(folder,"04-missing.png"),500);
                await navigation.PopAsync();
            }
            var customer = timedReview ? await OpenCustomerOrderAsync() : await OpenAfterSaleAsync(buyer,OrderAfterSaleRole.Buyer);
            if(fixedInspection)
            {
                AssertInspectionReportMissing(customer);
                await SaveScreenAsync(Path.Combine(folder,"04-missing.png"),500);
            }
            if(foodPickup)
            {
                AssertFoodPickup(customer);
                await SaveScreenAsync(Path.Combine(folder,"04-missing.png"),500);
            }
            else if(showLines)
            {
                var visits=caseData["visits"]!.AsArray();
                if(customer.Current!.Lines.Length!=visits.Count ||
                    customer.Current.Lines.Count(line=>line.Accepted)!=visits.Count(visit=>visit!["accepted"]!.GetValue<bool>()))
                    throw new InvalidOperationException("售后页显示的服务次数或验收次数有误。");
                foreach(var visit in visits)
                {
                    var key=visit!["key"]!.GetValue<Guid>();
                    var share=visit["share"]!.GetValue<decimal>();
                    var accepted=visit["accepted"]!.GetValue<bool>();
                    var label=Elements(customer).OfType<Label>().Single(item=>item.AutomationId==$"after-sale-visit-{key:D}");
                    if(!label.Text.Contains($"¥{share:F2}") || !(label.Text.Contains(accepted?"已验收":"未履约") || code=="S31" && accepted && label.Text.Contains("部分已验收")))
                        throw new InvalidOperationException("售后页的原成交分摊或验收状态有误。");
                    if(transcript && !label.Text.Contains($"{visit["minutes"]!.GetValue<int>()} 分钟"))
                        throw new InvalidOperationException("售后页转写批次没有显示成交时长。");
                }
                if(cleaning) AssertMeasured(customer);
                if(laundry) AssertLaundry(customer,false);
                if(maintenance&&!Elements(customer).OfType<Label>().Any(item=>item.AutomationId=="after-sale-funds" &&
                    item.Text.Contains("月度基础费实付 ¥180.00")))
                    throw new InvalidOperationException("巡检基础费与另付维修费未区分。");
                await SaveScreenAsync(Path.Combine(folder,"04-missing.png"),500);
            }
            if(counterHandoff)
            {
                AssertCounterHandoff(customer,false);
                await SaveScreenAsync(Path.Combine(folder,"04-missing.png"),500);
                await PressAsync(customer,shortDumplings?"after-sale-short-pickup":"after-sale-refuse");
                AssertCounterHandoff(customer,true);
                refusalFreeze=customer.Current!.Frozen;
                var orderPath=$"/api/hosted-shops/1/commerce/occasion-orders/{normal:D}";
                var key=caseData["ready"]!.GetValue<Guid>();
                if(!shortDumplings)
                {
                    using var repeated=await buyer.PostAsJsonAsync($"{orderPath}/hot-dish/refuse",new{key});
                    repeated.EnsureSuccessStatusCode();
                    repeatedRefusalCase=(await repeated.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
                }
                var request=new JsonObject{["key"]=key};
                if(dumpling) request["pieces"]=shortDumplings?9:12;
                else request["lineKey"]=caseData["line"]!.GetValue<Guid>();
                using var pickup=await buyer.PostAsJsonAsync($"{orderPath}/hot-dish/pickup",request);
                using var settle=await buyer.PostAsync($"{orderPath}/settle",null);
                blockedPickupDuringDispute=(int)pickup.StatusCode;
                blockedSettlementDuringDispute=(int)settle.StatusCode;
                if(blockedPickupDuringDispute!=409 || blockedSettlementDuringDispute!=409)
                    throw new InvalidOperationException("已拒收争议仍可自取或结算。");
            }
            else
            {
                var reason=Elements(customer).OfType<Editor>().Single(item=>item.AutomationId=="after-sale-reason");
                reason.Text=code switch {
                    "G08"=>"两盘番茄炒蛋只自取了第一盘，申请退回第二盘的实付。",
                    "G09"=>"套餐只收到卤鸡和米饭，少一份配菜，申请退回配菜的实付。",
                    "S19" when perUnit=>"厨房 A 已验收，厨房 B 未清洗，申请退回该台费用。",
                    "S19" when squareMeters=>"成交 8 平方米，只验收 6 平方米，申请退回未清洗的 2 平方米。",
                    "S19"=>"厨房和储物间已验收，走廊未清洗，申请退回该区域费用。",
                    "S20"=>"本单材料已交接，未完成递交，也没有受理回执。",
                    "S21"=>"首次到访已验收，第二次预约未到访。",
                    "S22"=>"第一批转写已经验收，第二批两分钟未交付。",
                    "S23"=>"入口灯箱已验收，收银展示架漏检。",
                    "S24"=>"只完成并验收第 1、3 次养护，申请退回第 2、4 次。",
                    "S30"=>"菜单初稿已验收，未收到源文件和商用授权。",
                "S31"=>"第二批只签收 12 份，少送两份。",
                "S32"=>"已到店交接，基础洗护未实施。",
                "S28"=>"仅付上门检测费，未收到约定报告，申请退款。",
                    "S29"=>"白衬衫已领回，蓝衬衫未交还，请按本件及已付加项处理。",
                    "S26"=>"月度首检已验收，第二次未巡检，申请退回该次基础费。",
                    _=>"寄养两天已接回，请核对未使用两天的款项。" };
                await PressAsync(customer,"after-sale-open");
            }
            AssertFrozen(customer);
            if(foodPickup)
            {
                using var denied=await buyer.PostAsJsonAsync($"/api/hosted-shops/1/commerce/occasion-orders/{normal:D}/hot-dish/pickup",
                    new{key=caseData["ready"]!.GetValue<Guid>(),lineKey=caseData["missing"]!.GetValue<Guid>()});
                blockedPickupDuringDispute=(int)denied.StatusCode;
                if(blockedPickupDuringDispute!=409) throw new InvalidOperationException("争议期间仍可补记未交付菜品的自取。");
            }
            if(document)
            {
                using var denied=await seller.GetAsync(ServiceFulfillment.FilePath(1,normal,true,caseData["material"]!.GetValue<Guid>(),null));
                if((int)denied.StatusCode!=404) throw new InvalidOperationException("争议期间承办人仍可下载材料。");
            }
            await SaveScreenAsync(Path.Combine(folder,"05-frozen.png"),500);
            await SubmitEvidenceAsync(customer,code switch {
                "G08"=>"核对本单自取凭据，只收到第一盘番茄炒蛋。",
                "G09"=>"自取时核对包装，只收到卤鸡和米饭，没有配菜。",
                "G10"=>"订单约定汤面分装，柜台给的是汤面同装，我没有接收。",
                "G11"=>shortDumplings?"柜台点数实取九个，缺三个。":"订单约定热食，柜台提供冷食，我没有接收。",
                "S19" when perUnit=>"客户已验收厨房 A 的清洗及另付加项，厨房 B 漏洗。",
                "S19" when squareMeters=>"核对验收记录，实际完成 6 平方米，另 2 平方米未做。",
                "S19"=>"已验收厨房和储物间，走廊没有交付凭据。",
                "S20"=>"客户已确认材料交接，未收到递交回执。",
                "S21"=>"客户提交首次验收记录，第二次没有签到或履约回执。",
                "S22"=>"客户确认首批第 2 版，第二批没有收到书面转写。",
                "S23"=>"已核对入口灯箱照片和报告，收银展示架没有巡检记录。",
                "S24"=>"第 1、3 次已经验收，第 2、4 次均未到访。",
                "S30"=>"初稿版本 v1 已验收，源文件与商用授权都未收到。",
                "S31"=>"第一批 16 份、第二批 12 份，已按实收签收。",
                "S32"=>"接宠原状已确认，未验收洗护，除结报价已拒绝。",
                "S28"=>"师傅已到场，但客户未收到检测报告。",
                "S29"=>"核对两件收衣吊牌，白衬衫已验收，蓝衬衫未领回。",
                "S26"=>"首检及维修已验收，第二次没有收到巡检报告。",
                _=>"客户已经接回宠物，提交本单归还照片。" },timedReview?0:2);
            await SaveScreenAsync(Path.Combine(folder,"06-buyer-evidence.png"),500);
            await navigation.PopAsync();
            if(timedReview) await navigation.PopAsync();

            if(counterHandoff||fixedInspection)
            {
                var held=await OpenAfterSaleAsync(reviewer,OrderAfterSaleRole.Reviewer);
                AssertFrozen(held);
                if(fixedInspection) AssertInspectionReportMissing(held);
                else AssertCounterHandoff(held,true);
                if(held.Current is not {CanResolve:false,ReviewNotBefore:null} || held.Current.Evidence.Length!=1)
                    throw new InvalidOperationException("应等双方举证后才可裁定。");
                var command=OrderAfterSale.Command(1,normal,OrderAfterSaleRole.Reviewer,OrderAfterSaleAction.Resolve,
                    "验证仅客户举证时不能裁定",Guid.Empty,retain:shortDumplings?[caseData["line"]!.GetValue<Guid>()]:[],category:code);
                using var blocked=await reviewer.PostAsJsonAsync(command.Path,command.Body);
                blockedDecisionBeforeBothEvidence=(int)blocked.StatusCode;
                if(blockedDecisionBeforeBothEvidence!=409) throw new InvalidOperationException("后台允许仅凭一方举证裁定。");
                await SaveScreenAsync(Path.Combine(folder,"08-reviewer-held.png"),500);
                await navigation.PopAsync();
            }

            var merchant = await OpenAfterSaleAsync(timedReview?merchantAccess:seller,OrderAfterSaleRole.Merchant);
            await SubmitEvidenceAsync(merchant,code switch {
                "G08"=>"核对柜台交接，第二盘没有客户自取凭据。",
                "G09"=>"核对本单柜台交接，配菜未交付，也没有自取凭据。",
                "G10"=>"柜台记录实际为汤面同装，客户已拒收。",
                "G11"=>shortDumplings?"交接记录登记热食九个。":"现场实际登记冷食，客户已拒收。",
                "S19" when perUnit=>"商家核对作业记录，厨房 B 未清洗。",
                "S19" when squareMeters=>"核对作业报告，2 平方米未清洗。",
                "S19"=>"核对作业报告，走廊未清洗。",
                "S20"=>"核对委托交接后确认未完成递交，未上传受理回执。",
                "S21"=>"商家核对到访记录，确认第二次未派员到访。",
                "S22"=>"商家核对版本记录，第二批尚未提交。",
                "S23"=>"入口灯箱已巡检并验收，收银展示架未上传报告和点位照片。",
                "S24"=>"核对档期及作业记录，第 2、4 次没有到访或报告。",
                "S30"=>"核对交付记录，初稿已送审，源文件与商用授权尚未交付。",
                "S31"=>"按分批签收记录，第二批少送两份。",
                "S32"=>"商家确认仅交接宠物，未洗护，也未收取加项。",
                "S28"=>"商家确认没有交付约定检测报告，维修加项未付款、未施工。",
                "S29"=>"按两件原吊牌核对，蓝衬衫尚无交还记录。",
                "S26"=>"核对签到和作业记录，第二次未巡检，维修加项已另单支付。",
                _=>"商家核对接管原状和前两天照护，提交接管照片。" },timedReview?0:1);
            if (merchant.Current!.Evidence.Length!=2) throw new InvalidOperationException("双方凭据未分别保存。");
            if(timedReview) AssertPrivateFieldsHidden(merchant);
            await SaveScreenAsync(Path.Combine(folder,"07-merchant-evidence.png"),500);
            await navigation.PopAsync();

            var review = await OpenAfterSaleAsync(reviewer,OrderAfterSaleRole.Reviewer);
            AssertFrozen(review);
            var reviewState = review.Current!;
            var retain=reviewState.Lines.Where(item=>item.MustRetain).Select(item=>item.Key).ToArray();
            var advice=code switch {
                "G08"=>"保留已自取的第一盘，未交付的第二盘按成交分摊原路退 18 元。",
                "G09"=>"保留已自取的卤鸡和米饭，未交付的配菜按成交分摊原路退 4 元。",
                "G10"=>"核对分装约定、同装记录和客户拒收，原路退 26 元。",
                "G11"=>shortDumplings?"实取九个，缺三个按原成交分摊及尾差原路退 5.05 元。":"核对热食约定、冷食记录和客户拒收，原路退 19.99 元。",
                "S19" when perUnit=>"保留厨房 A 及已验收的加项，漏洗厨房 B 按基础费原路退 160 元。",
                "S19" when squareMeters=>"核对清洗计量及验收凭据，未完成的 2 平方米按原成交分摊退 37 元。",
                "S19"=>"保留已验收的厨房和储物间，走廊按成交明细原路退 90 元。",
                "S20"=>"核对双方举证，本单未递交且缺回执，原路退回100元。",
                "S21"=>"核对双方凭据与本单到访，首次已验收，第二次按成交分摊原路退45元。",
                "S22"=>"保留已验收的第一批，漏转两分钟按原成交分摊原路退 25 元。",
                "S23"=>"已核对入口灯箱照片及客户验收，保留该点位，漏检点位按成交分摊原路退60元。",
                "S24"=>"保留已验收的第 1、3 次，未履约的第 2、4 次按原成交分摊退回 200.01 元。",
                "S28"=>"本单未交付检测报告，按检测费原付款退回 60 元。",
                "S29"=>"核对两件收衣原状、吊牌和交还凭据，蓝衬衫及对应未履约加项按原付款退款。",
                "S30"=>"核对初稿及验收记录，缺源文件和商用授权原路退款 120 元。",
                "S31"=>"按第二批实收 12 份，缺少两份原路退款 48 元。",
                "S32"=>"小型犬已交接，未实施基础洗护，原路退款 68 元。",
                "S26"=>"核对首检报告及客户验收，漏检的一次按原成交分摊退回基础费 90 元。",
                _=>"核对接管与归还照片和两天照护记录，原路退还未使用两天的款项。" };
            var uncheckedCommand=OrderAfterSale.Command(1,normal,OrderAfterSaleRole.Reviewer,OrderAfterSaleAction.Resolve,advice,Guid.Empty,retain:retain,category:code);
            if(counterHandoff||fixedInspection)
            {
                if(fixedInspection) AssertInspectionReportMissing(review);
                else AssertCounterHandoff(review,true);
                Guid[] expected=shortDumplings?[caseData["line"]!.GetValue<Guid>()]:[];
                if(reviewState is not {CanResolve:true,ReviewNotBefore:null} || !retain.SequenceEqual(expected) ||
                    !reviewState.Lines.Where(item=>item.CanRetain).Select(item=>item.Key).SequenceEqual(expected) || reviewState.Evidence.Length!=2)
                    throw new InvalidOperationException("复核须有双方证据，且只可结算已确认自取的件数。");
                if(shortDumplings)
                {
                    var unearned=OrderAfterSale.Command(1,normal,OrderAfterSaleRole.Reviewer,OrderAfterSaleAction.Resolve,
                        "验证禁止结算未交付的尾件",Guid.Empty,retain:[expected[0],caseData["tail"]!.GetValue<Guid>()],category:code);
                    using var blocked=await reviewer.PostAsJsonAsync(unearned.Path,unearned.Body);
                    blockedUnearnedDecision=(int)blocked.StatusCode;
                    if(blockedUnearnedDecision!=409) throw new InvalidOperationException("后台允许结算未交付尾件。");
                }
                await SaveScreenAsync(Path.Combine(folder,"08b-reviewer-eligible.png"),500);
            }
            else if(timedReview)
            {
                var due=caseData["due"]!.GetValue<DateTimeOffset>();
                if(reviewState.CanResolve || reviewState.ReviewNotBefore!=due ||
                    Elements(review).OfType<Button>().Any(item=>item.AutomationId=="after-sale-resolve"))
                    throw new InvalidOperationException("到期前出现裁定入口，或未显示准确的开放时间。");
                using var early=await reviewer.PostAsJsonAsync(uncheckedCommand.Path,uncheckedCommand.Body);
                if((int)early.StatusCode!=409) throw new InvalidOperationException("后台未拦截到期前裁定。");
                await SaveScreenAsync(Path.Combine(folder,"08-reviewer-held.png"),500);
                await AdvanceAsync(caseData,caseData[showLines?"afterDue":"due"]!);
                if(showLines)
                {
                    var settle=transcript ? $"/api/hosted-shops/1/commerce/document-orders/{normal:D}/settle"
                        : $"{ServiceFulfillment.Root(1,normal,false)}/settle";
                    using var blocked=await buyer.PostAsync(settle,null);
                    expiredSettlementStatus=(int)blocked.StatusCode;
                    if(expiredSettlementStatus!=409) throw new InvalidOperationException("套餐到期后争议期间仍可自行结算。");
                    await navigation.PopAsync();
                    var expired=await OpenCustomerOrderAsync();
                    AssertFrozen(expired);
                    if(garden && (expired.Current?.ExpiredGardenDispute!=true || !Elements(expired).OfType<Label>()
                        .Any(item=>item.AutomationId=="after-sale-expired-hold")))
                        throw new InvalidOperationException("到期前发起的争议未保持冻结。");
                    expiredFreeze=expired.Current!.Frozen;
                    await SaveScreenAsync(Path.Combine(folder,"08a-expired-frozen.png"),500);
                    await navigation.PopAsync();
                    await navigation.PopAsync();
                    review=await OpenAfterSaleAsync(reviewer,OrderAfterSaleRole.Reviewer);
                    AssertFrozen(review);
                }
                else await PressAsync(review,"after-sale-refresh");
                var line=caseData["line"]?.GetValue<Guid>()??Guid.Empty;
                var expectedRetained=garden||cleaning||foodPickup||laundry||deliveryService ? caseData["retained"]!.AsArray().Select(value=>value!.GetValue<Guid>()).ToArray()
                    : document ? Array.Empty<Guid>() : new[]{line};
                if(review.Current is not {CanResolve:true} || review.Current.RequiresPhotoReview!=inspection ||
                    review.Current.Photos.Length!=(inspection?1:0) ||
                    review.Current.Lines.Count(item=>item.CanRetain)!=expectedRetained.Length || !retain.SequenceEqual(expectedRetained))
                    throw new InvalidOperationException("到期后的裁定入口或可结算明细有误。");
                if((maintenance||transcript) && !Elements(review).OfType<Label>().Any(item=>item.AutomationId==$"after-sale-acceptance-{line:D}" &&
                    item.Text.Contains(caseData["proofKey"]!.GetValue<Guid>().ToString("D")) && (!transcript || item.Text.Contains("第 2 版"))))
                    throw new InvalidOperationException("复核页缺少本单已验收的履约凭据或版本。");
                if(cleaning) AssertMeasured(review);
                if(laundry) AssertLaundry(review,true);
                if(foodPickup) AssertFoodPickup(review);
                if(document)
                {
                    var forcePay=OrderAfterSale.Command(1,normal,OrderAfterSaleRole.Reviewer,OrderAfterSaleAction.Resolve,advice,Guid.Empty,retain:new[]{line});
                    using var rejected=await reviewer.PostAsJsonAsync(forcePay.Path,forcePay.Body);
                    if((int)rejected.StatusCode!=409)
                        throw new InvalidOperationException("后台未拦截强制结算缺回执明细。");
                }
                if(inspection)
                {
                    var shown=review.Current.Photos.Single();
                    var expected=caseData["photoKey"]!.GetValue<Guid>();
                    if(shown.TransferKey!=expected || shown.LineKey!=line ||
                        !Elements(review).OfType<Label>().Any(item=>item.AutomationId==$"after-sale-acceptance-{line:D}" &&
                            item.Text.Contains(caseData["proofKey"]!.GetValue<string>(),StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("复核页未显示本点位照片及客户验收记录。");
                    using var unverified=await reviewer.PostAsJsonAsync(uncheckedCommand.Path,uncheckedCommand.Body);
                    if((int)unverified.StatusCode!=409) throw new InvalidOperationException("后台未拦截未核对照片的裁定。");
                    var buttonId=$"after-sale-photo-{expected:D}";
                    await PressAsync(review,buttonId);
                    if(!Elements(review).OfType<Image>().Any(item=>item.AutomationId==buttonId+"-preview" && item.IsVisible && item.Source is not null))
                        throw new InvalidOperationException("未打开已验收点位的现场照片。");
                    if(review.Content is ScrollView scroller)
                        await scroller.ScrollToAsync(Elements(review).OfType<Button>().Single(item=>item.AutomationId==buttonId),ScrollToPosition.Start,false);
                    Elements(review).OfType<CheckBox>().Single(item=>item.AutomationId=="after-sale-photo-attestation").IsChecked=true;
                }
                AssertPrivateFieldsHidden(review);
                await SaveScreenAsync(Path.Combine(folder,"08b-reviewer-eligible.png"),500);
            }
            else
            {
                if (!reviewState.CanResolve || reviewState.Photos.Length!=2 || retain.Length!=2)
                    throw new InvalidOperationException("复核没有获得可核对的照片或成交明细。");
                using (var incomplete=await reviewer.PostAsJsonAsync(uncheckedCommand.Path,uncheckedCommand.Body))
                    if (incomplete.StatusCode!=System.Net.HttpStatusCode.Conflict)
                        throw new InvalidOperationException("后台没有拦截未核对照片的裁定。");
                foreach (var attachment in reviewState.Photos)
                    await PressAsync(review,$"after-sale-photo-{attachment.TransferKey:D}");
                if (Elements(review).OfType<Image>().Count(image=>image.IsVisible && image.Source is not null)!=2)
                    throw new InvalidOperationException("复核员未能查看两张交接原件。");
                if (review.Content is ScrollView scroll)
                    await scroll.ScrollToAsync(Elements(review).OfType<Button>().First(item=>item.AutomationId?.StartsWith("after-sale-photo-")==true),
                        ScrollToPosition.Start,false);
                await SaveScreenAsync(Path.Combine(folder,"08-reviewer-photos.png"),500);
                Elements(review).OfType<CheckBox>().Single(item=>item.AutomationId=="after-sale-photo-attestation").IsChecked=true;
            }
            Elements(review).OfType<Editor>().Single(item=>item.AutomationId=="after-sale-decision-text").Text=advice;
            await PressAsync(review,"after-sale-resolve");
            var firstKey=review.Current!.RefundKey;
            if (firstKey is null || review.Current.ApprovedRefund!=refund || decisionRequest is null)
                throw new InvalidOperationException("裁定金额或退款凭据有误。");
            await WriteAsync(reviewer,decisionRequest.Value.Path,decisionRequest.Value.Body,default);
            for (var attempt=0; attempt<30 && review.Current?.CanClose!=true; attempt++)
            {
                await Task.Delay(500);
                await PressAsync(review,"after-sale-refresh");
            }
            if (review.Current?.CanClose!=true) throw new InvalidOperationException("未收到隔离支付退款回执。");
            if (review.Current!.RefundKey!=firstKey) throw new InvalidOperationException("重复裁定返回了不同的退款凭据。");
            await PressAsync(review,"after-sale-close");
            if (closureRequest is null) throw new InvalidOperationException("结案请求未提交。");
            await WriteAsync(reviewer,closureRequest.Value.Path,closureRequest.Value.Body,default);
            await navigation.PopAsync();

            customer=timedReview?await OpenCustomerOrderAsync():await OpenAfterSaleAsync(buyer,OrderAfterSaleRole.Buyer);
            var final=customer.Current!;
            if (!final.Closed || final.Frozen!=0m || final.RefundedAt is null || final.RefundKey!=firstKey ||
                Elements(customer).OfType<Label>().Single(item=>item.AutomationId=="after-sale-refund").Text is not { } receipt ||
                !receipt.Contains($"已原路退回 ¥{refund:F2}",StringComparison.Ordinal))
                throw new InvalidOperationException("客户端未显示实际原路退款结果。");
            Guid? extraRefundKey=null;
            if(laundry && caseData["extraFrozen"]!.GetValue<decimal>()>0)
            {
                var labels=Elements(customer).OfType<Label>().ToArray();
                var extra=final.RefundReceipts!.Single(r=>r.IsSupplement);
                var principal=final.RefundReceipts!.Single(r=>!r.IsSupplement);
                if(!labels.Single(li=>li.AutomationId=="after-sale-extra-refund").Text.Contains("加项付款 · 已原路退回 ¥6.50") ||
                    !labels.Single(li=>li.AutomationId=="after-sale-base-refund").Text.Contains("洗护付款 · 已原路退回 ¥28.50") ||
                    principal.RefundKey!=firstKey || extra.AppliedAt is null || principal.AppliedAt is null)
                    throw new InvalidOperationException("客户页没有分别展示两个已退款的原支付凭据。");
                extraRefundKey=extra.RefundKey;
            }
            if(timedReview)
            {
                AssertPrivateFieldsHidden(customer);
                await File.WriteAllTextAsync(Path.Combine(folder,"after-sale-checks.json"),JsonSerializer.Serialize(new
                {
                    orderEntry=true,earlyDecision=409,eligibleAt=caseData["due"],privateFieldsHidden=true,
                    replayed=new[]{"resolve","close"},refundKey=firstKey,extraRefundKey,
                    missingReceipt=document?true:(bool?)null,workerAccessDuringDispute=document?404:(int?)null,
                    reviewedPhoto=inspection?caseData["photoKey"]:null,reviewedAcceptance=inspection?caseData["proofKey"]:null,
                    expiredFreeze,expiredSettlementStatus,blockedPickupDuringDispute,
                    blockedSettlementDuringDispute,blockedDecisionBeforeBothEvidence,blockedUnearnedDecision,refusalFreeze,repeatedRefusalCase
                }));
            }
            if(counterHandoff) AssertCounterHandoff(customer,true);
            if(fixedInspection) AssertInspectionReportMissing(customer);
            await SaveScreenAsync(Path.Combine(folder,"09-buyer-refunded.png"),500);
            await navigation.PopAsync();
            if(timedReview) await navigation.PopAsync();

            async Task<OrderAfterSalePage> OpenCustomerOrderAsync(Guid? key=null)
            {
                var identity=new IdentityMockService();
                await identity.SignInAsync();
                var shops=new ShopRegistrationService(buyer,new SettingsService(),identity);
                var model=new StoreCheckoutViewModel(shops,null,null);
                model.ApplyQueryAttributes(new Dictionary<string,object>{{"section","orders"},{"shopId","1"}});
                var orders=new StoreCheckoutView(model,shops);
                await navigation.PushAsync(orders);
                Button FindEntry()=>Elements(orders).OfType<Button>().SingleOrDefault(item=>item.Text=="订单售后" &&
                    item.IsVisible && item.BindingContext is StoreOrder record && record.RequestId==(key??normal));
                await WaitAsync(()=>FindEntry() is not null || model.Message.Length>0,"订单页售后入口未加载。");
                var entry=FindEntry()??throw new InvalidOperationException(model.Message);
                if(!File.Exists(Path.Combine(folder,"00-order-entry.png")))
                    await SaveScreenAsync(Path.Combine(folder,"00-order-entry.png"),500);
                ((IButton)entry).Clicked();
                await WaitAsync(()=>navigation.CurrentPage is OrderAfterSalePage target && !target.Busy &&
                    (target.Current is not null || target.Failure is not null),"订单页未打开本人售后。");
                var page=(OrderAfterSalePage)navigation.CurrentPage;
                if(page.Failure is { } problem) throw new InvalidOperationException(problem);
                AssertPrivateFieldsHidden(page);
                return page;
            }

            async Task<OrderAfterSalePage> OpenAfterSaleAsync(HttpClient client,OrderAfterSaleRole role,Guid? key=null)
            {
                var id=key??normal;
                var page=new OrderAfterSalePage(1,id,role,async ct=>
                    (await client.GetFromJsonAsync<OrderAfterSaleView>(OrderAfterSale.ViewPath(1,id,role),ct))!,
                    (path, body, ct)=>WriteAsync(client,path,body,ct),
                    async (path,ct)=>
                    {
                        var bytes=await client.GetByteArrayAsync(path,ct);
                        if(inspection)
                        {
                            if(Convert.ToHexStringLower(SHA256.HashData(bytes))!=caseData["photoDigest"]!.GetValue<string>())
                                throw new InvalidOperationException("现场照片和本点位上传凭据不一致。");
                            return bytes;
                        }
                        var intake=(await BoardingPhotoFixtureAsync(FulfillmentAction.BoardIntake)).Bytes;
                        var returned=(await BoardingPhotoFixtureAsync(FulfillmentAction.BoardReturn)).Bytes;
                        if (!bytes.SequenceEqual(intake) && !bytes.SequenceEqual(returned))
                            throw new InvalidOperationException("复核照片与原附件不一致。");
                        return bytes;
                    });
                await navigation.PushAsync(page);
                await WaitAsync(()=>page.Failure is not null || page.Current is not null && !page.Busy,"售后页未加载。");
                if (page.Failure is { } error) throw new InvalidOperationException(error);
                return page;
            }

            async Task WriteAsync(HttpClient client,string path,JsonObject body,CancellationToken ct)
            {
                using var reply=await client.PostAsJsonAsync(path,body,ct);
                var response=await reply.Content.ReadAsStringAsync(ct);
                if (!reply.IsSuccessStatusCode) throw new InvalidOperationException($"{path} {(int)reply.StatusCode} {response}");
                if (path.EndsWith("/resolve",StringComparison.Ordinal) ||
                    fixedInspection && path==$"api/hosted-shops/1/api/repair-refunds/{normal:D}/inspection") decisionRequest=(path,body);
                if (path.EndsWith("/refund",StringComparison.Ordinal)) closureRequest=(path,body);
            }

            void AssertFrozen(OrderAfterSalePage page)
            {
                var paid=code switch { "G08"=>36m,"G09"=>30m,"G10"=>26m,"G11"=>19.99m,"S19" or "S29" or "S30" or "S31" or "S32"=>caseData["total"]!.GetValue<decimal>(),"S20"=>100m,"S21"=>90m,"S22"=>37.50m,"S23"=>120m,"S28"=>60m,"S24"=>399.99m,"S26"=>180m,_=>320.04m };
                if (page.Current is not { RefundedAt:null } current || current.Paid!=paid || current.Frozen!=refund ||
                    !Elements(page).OfType<Label>().Single(item=>item.AutomationId=="after-sale-funds").Text.Contains($"冻结金额 ¥{refund:F2}"))
                    throw new InvalidOperationException("复核前冻结金额显示错误。");
                if(timedReview) AssertPrivateFieldsHidden(page);
                if(laundry) AssertLaundry(page,true);
            }
            void AssertLaundry(OrderAfterSalePage page,bool frozen)
            {
                var labels=Elements(page).OfType<Label>().ToArray();
                if(labels.Single(li=>li.AutomationId=="after-sale-laundry-payments").Text!="洗护实付 ¥57.00 · 加项另付 ¥6.50")
                    throw new InvalidOperationException("洗护与加项实付未分别显示。");
                if(frozen && labels.Single(li=>li.AutomationId=="after-sale-laundry-holds").Text!=
                    $"洗护冻结 ¥28.50 · 加项冻结 ¥{caseData["extraFrozen"]!.GetValue<decimal>():F2}")
                    throw new InvalidOperationException("两笔付款的冻结金额不符。");
                foreach(var visit in caseData["visits"]!.AsArray())
                {
                    var line=visit!["key"]!.GetValue<Guid>();
                    var text=labels.Single(li=>li.AutomationId==$"after-sale-laundry-handoff-{line:D}").Text;
                    if(!text.Contains(visit["handoff"]!.GetValue<Guid>().ToString("D")) || !text.Contains(visit["label"]!.GetValue<string>()) ||
                        !text.Contains(visit["condition"]!.GetValue<string>()) || !text.Contains("客户已确认"))
                        throw new InvalidOperationException("售后页未显示本件吊牌、原状或收衣凭据。");
                }
            }

            void AssertFoodPickup(OrderAfterSalePage page)
            {
                var expected=caseData["pickupLines"]!.AsArray();
                var labels=Elements(page).OfType<Label>().ToArray();
                if(page.Current is not { } view || !view.Lines.Select(item=>item.Key)
                    .SequenceEqual(expected.Select(item=>item!["key"]!.GetValue<Guid>())))
                    throw new InvalidOperationException("自取售后明细没有按成交项目显示。");
                foreach(var item in expected)
                {
                    var key=item!["key"]!.GetValue<Guid>();
                    var amount=item["amount"]!.GetValue<decimal>();
                    var picked=item["picked"]!.GetValue<bool>();
                    var text=$"{item["label"]!.GetValue<string>()} · ¥{amount:F2} · {(picked?"已自取":"未自取")}";
                    var proof=labels.SingleOrDefault(label=>label.AutomationId==$"after-sale-acceptance-{key:D}");
                    if(!labels.Any(label=>label.Text==text) || picked && proof?.Text.Contains($"自取凭据 {item["proofKey"]!.GetValue<Guid>():D}")!=true ||
                        !picked && proof is not null)
                        throw new InvalidOperationException("自取明细未正确显示自取状态、实付分摊或凭据。");
                }
            }
            void AssertMeasured(OrderAfterSalePage page)
            {
                if(perUnit && Elements(page).OfType<Label>().Single(item=>item.AutomationId=="after-sale-cleaning-payments").Text
                    !="基础清洗实付 ¥320.00 · 加项另付 ¥40.00")
                    throw new InvalidOperationException("按台清洗基础费与加项未区分。");
                foreach(var visit in caseData["visits"]!.AsArray())
                {
                    var key=visit!["key"]!.GetValue<Guid>();
                    var ordered=visit["ordered"]!.GetValue<int>();
                    var completed=visit["completed"]!.GetValue<int>();
                    var unit=visit["unit"]!.GetValue<string>();
                    var record=Elements(page).OfType<Label>().Single(item=>item.AutomationId==$"after-sale-measurement-{key:D}").Text;
                    if(!record.Contains($"成交 {ordered} {unit} · 已验收 {completed} {unit}") ||
                        ordered>completed && !record.Contains($"未验收 {ordered-completed} {unit}（¥{refund:F2}）"))
                        throw new InvalidOperationException("清洗计量未显示成交数量、已验收数量及未验收款。");
                    if(completed>0 && completed<ordered && !Elements(page).OfType<Label>()
                        .Any(item=>item.Text?.Contains("部分已验收") == true))
                        throw new InvalidOperationException("同一成交明细中的部分清洗不能显示为全部验收。");
                    if(completed>0 && !Elements(page).OfType<Label>().Any(item=>item.AutomationId==$"after-sale-acceptance-{key:D}" &&
                        item.Text.Contains(visit["proofKey"]!.GetValue<Guid>().ToString("D"))))
                        throw new InvalidOperationException("清洗复核页缺少已验收明细的履约凭据。");
                }
            }
            void AssertCounterHandoff(OrderAfterSalePage page,bool confirmed)
            {
                var labels=Elements(page).OfType<Label>().ToArray();
                var buttons=Elements(page).OfType<Button>().ToArray();
                var packaging=labels.Single(item=>item.AutomationId=="after-sale-packaging");
                var expected=noodle?"成交约定 汤面分装 · 柜台登记 汤面同装":
                    $"成交约定 热食 · 柜台登记 {(shortDumplings?"热食":"冷食")}";
                if(packaging.Text!=expected ||
                    labels.Any(item=>item.AutomationId=="after-sale-refused")!=(confirmed&&!shortDumplings) ||
                    buttons.Any(item=>item.AutomationId=="after-sale-refuse")!=(!confirmed&&!shortDumplings))
                    throw new InvalidOperationException("售后页未准确显示成交出餐方式或拒收状态。");
                if(!dumpling) return;
                var count=$"成交 12 个 · 柜台登记 {(shortDumplings?9:12)} 个 · 已自取 {(confirmed&&shortDumplings?9:0)} 个";
                if(labels.Single(item=>item.AutomationId=="after-sale-pieces").Text!=count ||
                    buttons.Any(item=>item.AutomationId=="after-sale-short-pickup")!=(!confirmed&&shortDumplings))
                    throw new InvalidOperationException("售后页的成交、交接或自取件数有误。");
                if(!confirmed || !shortDumplings) return;
                var line=caseData["line"]!.GetValue<Guid>();
                var tail=caseData["tail"]!.GetValue<Guid>();
                if(!labels.Single(item=>item.AutomationId==$"after-sale-measurement-{line:D}").Text.Contains("已自取 9 个 · 未自取 2 个（¥3.32）") ||
                    !labels.Single(item=>item.AutomationId==$"after-sale-measurement-{tail:D}").Text.Contains("未自取 1 个（¥1.73）") ||
                    !labels.Single(item=>item.AutomationId==$"after-sale-acceptance-{line:D}").Text.Contains("自取凭据"))
                    throw new InvalidOperationException("售后页缺少自取、未交付分摊或尾差凭据。");
            }

            void AssertInspectionReportMissing(OrderAfterSalePage page)
            {
                var labels=Elements(page).OfType<Label>().ToArray();
                if(labels.Single(item=>item.AutomationId=="after-sale-inspection-report").Text!="缺少检测报告，检测费不可结算。" ||
                    labels.Single(item=>item.AutomationId=="after-sale-inspection-payments").Text!="检测费实付 ¥60.00 · 维修及配件另付 ¥0.00" ||
                    page.Current!.Lines.Single().CanRetain)
                    throw new InvalidOperationException("售后页需准确区分独立检测费、未付加项与缺报告状态。");
            }

            void AssertPrivateFieldsHidden(OrderAfterSalePage page)
            {
                var visible=string.Join('\n',Elements(page).OfType<Label>().Where(item=>item.IsVisible).Select(item=>item.Text));
                if(transcript)
                {
                    if(new[]{"sourceKey","sourceRequest","sourceDigest"}.Any(field=>visible.Contains(caseData[field]!.ToString(),StringComparison.OrdinalIgnoreCase)) ||
                        page.Current?.Photos.Length!=0)
                        throw new InvalidOperationException("售后页包含原录音引用。");
                    return;
                }
                if(inspection||showLines||counterHandoff||fixedInspection) return;
                if(document)
                {
                    if(page.Current?.HasVerifiedDelegationReceipt!=false || !visible.Contains("缺少有效递交回执",StringComparison.Ordinal) ||
                        visible.Contains(caseData["marker"]!.GetValue<string>(),StringComparison.Ordinal))
                        throw new InvalidOperationException("售后页未显示缺回执状态，或带出了原材料。");
                    return;
                }
                if(visible.Contains(caseData["address"]!.GetValue<string>(),StringComparison.Ordinal) ||
                    visible.Contains(caseData["keyReference"]!.GetValue<string>(),StringComparison.OrdinalIgnoreCase) ||
                    visible.Contains("钥匙",StringComparison.Ordinal) || visible.Contains("查看地址",StringComparison.Ordinal))
                    throw new InvalidOperationException("售后页显示了地址或钥匙信息。");
            }
            static async Task SubmitEvidenceAsync(OrderAfterSalePage page,string statement,int selected)
            {
                Elements(page).OfType<Editor>().Single(item=>item.AutomationId=="after-sale-evidence-text").Text=statement;
                if(selected>0) Elements(page).OfType<Picker>().Single(item=>item.AutomationId=="after-sale-evidence-photo").SelectedIndex=selected;
                await PressAsync(page,"after-sale-evidence");
            }
            static async Task PressAsync(OrderAfterSalePage page,string action)
            {
                ((IButton)Elements(page).OfType<Button>().Single(item=>item.AutomationId==action)).Clicked();
                await WaitAsync(()=>!page.Busy,$"售后操作未完成 {action}");
                if (page.Failure is { } error) throw new InvalidOperationException(error);
            }
        }

        async Task WalkDelegatedPickupAsync(JsonNode caseData)
        {
            using var delegateHttp = new HttpClient(new FixtureTransport(endpoint, caseData["pickupToken"]!.GetValue<string>(),
                fulfillment: true)) { BaseAddress = endpoint };
            var delegatePerson = caseData["pickup"]!.GetValue<string>();
            await GrantAsync(caseData["shortExpiryLocal"]!.GetValue<string>());
            var revoked = await OfferReturnAsync();
            await OpenPickupAsync(delegateHttp, revoked, authorized: true);
            await SaveScreenAsync(Path.Combine(folder, "05-delegate-checklist.png"), 500);
            await navigation.PopAsync();
            await OpenPickupAsync(buyer, revoked, authorized: false);
            await navigation.PopAsync();
            await RevokeAsync();
            await ExpectDeniedAsync(delegateHttp, revoked);
            var revokedPage = await OpenPickupAsync(delegateHttp, revoked, authorized: false);
            if (revokedPage.Receipt is not null) throw new InvalidOperationException("撤销后仍显示归还清单。");
            await SaveScreenAsync(Path.Combine(folder, "06-revoked.png"), 500);
            await navigation.PopAsync();

            await GrantAsync(caseData["shortExpiryLocal"]!.GetValue<string>());
            var expired = await OfferReturnAsync();
            var expiringPage = await OpenPickupAsync(delegateHttp, expired, authorized: true);
            await AdvanceAsync(caseData, caseData["shortExpiry"]!);
            await PressAsync(expiringPage, "boarding-confirm");
            if (expiringPage.Receipt is not null) throw new InvalidOperationException("到期时仍可确认归还。");
            await ExpectDeniedAsync(delegateHttp, expired);
            await SaveScreenAsync(Path.Combine(folder, "07-expired.png"), 500);
            await navigation.PopAsync();
            await RevokeAsync();

            await GrantAsync("");
            var signedTransfer = await OfferReturnAsync();
            var pickup = await OpenPickupAsync(delegateHttp, signedTransfer, authorized: true);
            await PressAsync(pickup, "boarding-confirm");
            var signed = pickup.Receipt;
            if (signed?.ConfirmedAt is null) throw new InvalidOperationException("未显示代接人成功签收。");
            await SaveScreenAsync(Path.Combine(folder, "08-signed.png"), 500);
            await navigation.PopAsync();
            var customer = await OpenAsync(normal, false);
            if (customer.Current!.Boarding?.ReturnConfirmed != true)
                throw new InvalidOperationException("客户未看到代接签收。");
            await ClickAsync(customer, "boarding-return-photo");
            await SaveScreenAsync(Path.Combine(folder, "04-missing.png"), 500);
            await navigation.PopAsync();
            await File.WriteAllTextAsync(Path.Combine(folder, "pickup-checks.json"), JsonSerializer.Serialize(new
            {
                signedTransfer, signedEvidence = signed.EvidenceKey, confirmedAt = signed.ConfirmedAt, delegatePerson,
                revokedTransfer = revoked, expiredTransfer = expired, deniedMethods = new[] { "GET checklist", "GET photo", "POST confirm" },
                expiryBoundary = caseData["shortExpiry"]!.GetValue<string>()
            }));

            async Task GrantAsync(string ends)
            {
                var page = await OpenAsync(normal, false);
                Fill(page, FulfillmentAction.BoardDelegate, null, ("delegate", delegatePerson), ("expires", ends));
                await ActAsync(page, FulfillmentAction.BoardDelegate);
                await navigation.PopAsync();
            }

            async Task RevokeAsync()
            {
                var page = await OpenAsync(normal, false);
                await ActAsync(page, FulfillmentAction.BoardRevoke);
                await navigation.PopAsync();
            }

            async Task<BoardingPickupPage> OpenPickupAsync(HttpClient client, Guid transfer, bool authorized)
            {
                var page = new BoardingPickupPage(async (order, handover, confirm, ct) =>
                {
                    using var request = new HttpRequestMessage(confirm ? HttpMethod.Post : HttpMethod.Get,
                        ServiceFulfillment.BoardingPickupPath(1, order, handover));
                    using var response = await client.SendAsync(request, ct);
                    response.EnsureSuccessStatusCode();
                    return (await response.Content.ReadFromJsonAsync<ServiceBoardingPickup>(ct))!;
                }, async (order, handover, ct) =>
                {
                    var bytes = await client.GetByteArrayAsync(ServiceFulfillment.BoardingPhotoPath(1, order, handover, pickup: true), ct);
                    var fixture = await BoardingPhotoFixtureAsync(FulfillmentAction.BoardReturn);
                    if (!bytes.SequenceEqual(fixture.Bytes)) throw new InvalidOperationException("代接归还照片与本次上传不一致。");
                    return bytes;
                });
                await navigation.PushAsync(page);
                Elements(page).OfType<Entry>().Single(item => item.AutomationId == "boarding-code").Text = $"{normal:D}/{transfer:D}";
                await PressAsync(page, "boarding-lookup");
                if ((page.Receipt is not null) != authorized ||
                    Elements(page).OfType<Image>().Single(item => item.AutomationId == "boarding-photo").IsVisible != authorized)
                    throw new InvalidOperationException("代接清单或照片显示的权限与本单授权不一致。");
                return page;
            }

            async Task ExpectDeniedAsync(HttpClient client, Guid transfer)
            {
                var path = ServiceFulfillment.BoardingPickupPath(1, normal, transfer);
                foreach (var (method, route) in new[] { (HttpMethod.Get, path), (HttpMethod.Get, path + "/photo"), (HttpMethod.Post, path) })
                {
                    using var request = new HttpRequestMessage(method, route);
                    using var response = await client.SendAsync(request);
                    if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
                        throw new InvalidOperationException($"代接失效后仍允许 {method}，状态 {(int)response.StatusCode}。");
                }
            }

            static async Task PressAsync(BoardingPickupPage page, string id)
            {
                var button = Elements(page).OfType<Button>().Single(item => item.AutomationId == id);
                if (!button.IsVisible) throw new InvalidOperationException("代接页面缺少可操作入口。");
                ((IButton)button).Clicked();
                await WaitAsync(() => !page.Busy, "代接操作未完成。");
            }
        }

        async Task<Guid> OfferReturnAsync()
        {
            var worker = await OpenAsync(normal, true);
            Fill(worker, FulfillmentAction.BoardReturn, null,
                ("condition", "模拟归还：核对同一宠物的状态和随身用品。"));
            await ActAsync(worker, FulfillmentAction.BoardReturn);
            var transfer = worker.Current?.Boarding?.ReturnKey ?? throw new InvalidOperationException("归还凭据未保存。");
            await navigation.PopAsync();
            return transfer;
        }

        static async Task<(string Name, byte[] Bytes)> BoardingPhotoFixtureAsync(FulfillmentAction action)
        {
            var file = action == FulfillmentAction.BoardIntake ? "Intake.png" : "Return.jpg";
            await using var stream = typeof(NativeListingAcceptance).Assembly.GetManifestResourceStream($"BoardingFixtures.{file}")!;
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes);
            return (file, bytes.ToArray());
        }

        async Task AdvanceAsync(JsonNode caseData, JsonNode time)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "/fixture/fulfillment-clock?at=" + Uri.EscapeDataString(time.GetValue<string>()));
            request.Headers.Add("X-Fixture-Clock", caseData["clockKey"]!.GetValue<string>());
            using var response = await seller.SendAsync(request);
            response.EnsureSuccessStatusCode();
        }

        static void Fill(ServiceFulfillmentPage page, FulfillmentAction action, Guid? line, params (string Key, string Value)[] values)
        {
            foreach (var (key, value) in values)
                Elements(page).OfType<Entry>().Single(item => item.AutomationId == $"fulfillment-input-{action}-{line:D}-{key}").Text = value;
        }

        async Task WalkAsync(Guid order, bool incomplete)
        {
            var customer = await OpenAsync(order, false);
            var lines = customer.Current!.Lines.Select(line => line.LineKey).ToArray();
            if (document)
            {
                Elements(customer).OfType<CheckBox>().Single(box => box.AutomationId == "fulfillment-authorize").IsChecked = true;
                await ActAsync(customer, FulfillmentAction.Material);
                if (!incomplete) await SaveScreenAsync(Path.Combine(folder, "01-customer.png"), 500);
            }
            await navigation.PopAsync();
            foreach (var line in incomplete && !document ? lines[..^1] : lines)
            {
                var worker = await OpenAsync(order, true);
                await ActAsync(worker, FulfillmentAction.Handoff, line);
                await navigation.PopAsync();
                customer = await OpenAsync(order, false);
                await ActAsync(customer, FulfillmentAction.Confirm, line);
                await navigation.PopAsync();

                worker = await OpenAsync(order, true);
                if (document) await ClickAsync(worker, "fulfillment-material");
                await ActAsync(worker, FulfillmentAction.Work, line);
                if (document && incomplete)
                {
                    await navigation.PopAsync();
                    break;
                }
                await ActAsync(worker, document ? FulfillmentAction.Receipt : FulfillmentAction.Photo, line);
                if (!incomplete) await SaveScreenAsync(Path.Combine(folder, "02-worker.png"), 500);
                Elements(worker).OfType<Editor>().Single(item => item.AutomationId == $"fulfillment-report-{line:D}").Text = "模拟履约已完成，附上本单凭据";
                await ActAsync(worker, FulfillmentAction.Report, line);
                await navigation.PopAsync();

                customer = await OpenAsync(order, false);
                await ClickAsync(customer, document ? "fulfillment-receipt" : $"fulfillment-photo-{line:D}");
                if (!incomplete && !document) await SaveScreenAsync(Path.Combine(folder, "01-customer.png"), 500);
                if (!incomplete) await SaveScreenAsync(Path.Combine(folder, "03-accept.png"), 500);
                await ActAsync(customer, FulfillmentAction.Accept, line);
                await navigation.PopAsync();
            }
            customer = await OpenAsync(order, false);
            if (incomplete)
            {
                if (ServiceFulfillment.Steps(customer.Current!, false).Any(step => step.Action == FulfillmentAction.Settle))
                    throw new InvalidOperationException("未履约订单出现结算按钮。");
                await SaveScreenAsync(Path.Combine(folder, "04-missing.png"), 500);
            }
            else
            {
                await ActAsync(customer, FulfillmentAction.Settle);
                await SaveScreenAsync(Path.Combine(folder, "05-settled.png"), 500);
            }
            await navigation.PopAsync();
        }

        async Task<ServiceFulfillmentPage> OpenAsync(Guid order, bool worker)
        {
            var http = worker ? seller : buyer;
            var page = new ServiceFulfillmentPage(1, order, worker,
                async ct => await http.GetFromJsonAsync<ServiceFulfillmentOrder>(ServiceFulfillment.ViewPath(1, order, worker), ct)
                    ?? throw new InvalidOperationException("订单履约未加载。"),
                async (method, path, payload, ct) =>
                {
                    using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(payload) };
                    using var reply = await http.SendAsync(request, ct);
                    if (!reply.IsSuccessStatusCode) throw new InvalidOperationException($"{path} {(int)reply.StatusCode} {await reply.Content.ReadAsStringAsync(ct)}");
                },
                async (path, ct) =>
                {
                    using var reply = await http.GetAsync(path, ct);
                    reply.EnsureSuccessStatusCode();
                    return (reply.Content.Headers.ContentDisposition?.FileNameStar ?? "模拟凭据",
                        await reply.Content.ReadAsByteArrayAsync(ct));
                })
            {
                FixtureFilePicker = async (action, _) => action is FulfillmentAction.BoardIntake or FulfillmentAction.BoardReturn
                    ? await BoardingPhotoFixtureAsync(action)
                    : (action == FulfillmentAction.Photo
                    ? ("inspection.png", photo)
                    : ("fixture.txt", Encoding.UTF8.GetBytes(action == FulfillmentAction.Material ? "模拟委托材料" : "模拟受理回执"))),
                FixtureFileSaver = (_, bytes, _) =>
                {
                    if (document ? !Encoding.UTF8.GetString(bytes).StartsWith("模拟", StringComparison.Ordinal) : !bytes.SequenceEqual(photo))
                        throw new InvalidOperationException("领取的文件与本单模拟文件不同。");
                    return Task.CompletedTask;
                }
            };
            await navigation.PushAsync(page);
            await WaitAsync(() => page.Failure is not null || page.Current is not null && !page.Busy, "订单履约页未加载。");
            if (page.Failure is { } error) throw new InvalidOperationException(error);
            return page;
        }

        Task ActAsync(ServiceFulfillmentPage page, FulfillmentAction action, Guid? line = null) =>
            ClickAsync(page, $"fulfillment-{action}-{line:D}");

        async Task ClickAsync(ServiceFulfillmentPage page, string id)
        {
            await WaitAsync(() => Elements(page).OfType<Button>().Any(item => item.AutomationId == id), $"缺少履约入口 {id}");
            ((IButton)Elements(page).OfType<Button>().Single(item => item.AutomationId == id)).Clicked();
            await WaitAsync(() => !page.Busy, $"履约操作未完成 {id}");
            if (page.Failure is { } error) throw new InvalidOperationException(error);
        }
    }

    private static async Task RunAsync(NavigationPage navigation, ShopListingTemplatesPage editor,
        ShopRegistrationService service, Uri endpoint, IEnumerable<string> drafts, string evidence)
    {
        const string kind = "draft";
        await WaitAsync(() => editor.AcceptanceReady, "店铺模板未加载");
        foreach (var row in drafts)
        {
            var fields = row.Split('|');
            var (code, id) = (fields[0], fields[1]);
            var key = Guid.Parse(id);
            await editor.OpenAcceptanceDraftAsync(key);
            var gallery = await service.GetListingGalleryAsync(1, kind, id, default);
            var initial = gallery.Images.Single(image => image.IsPrimary).ImageKey;
            if (fields.Length==8 && fields[4]=="trial")
            {
                var draft=await service.GetListingDraftAsync(1,key,default);
                if(draft.TemplateVersion!=int.Parse(fields[2],System.Globalization.CultureInfo.InvariantCulture) || initial!=Guid.Parse(fields[3]))
                    throw new InvalidOperationException($"{code} 草稿版本或主图不一致");
                var folder=Path.Combine(evidence,code);
                Directory.CreateDirectory(folder);
                var expected=SHA256.HashData(await service.GetListingImageAsync(1,kind,id,initial,false,default));
                await WaitAsync(()=>editor.AcceptanceReady && FindImage(editor) is not null,$"{code}编辑页未显示主图");
                await CheckImageAsync(editor,expected,code,"editor");
                await SaveScreenAsync(Path.Combine(folder,"01-editor.png"));
                var quantity=int.Parse(fields[7],System.Globalization.CultureInfo.InvariantCulture);
                await RunTrialAsync(navigation,endpoint,fields[6],key,code,Guid.TryParse(fields[5],out var quote)?quote:null,quantity,expected,folder);
                await File.AppendAllTextAsync(Path.Combine(evidence,"receipts.tsv"),$"{code}\t{id}\t{draft.TemplateVersion}\t{initial:D}\t{gallery.Revision}\n");
                continue;
            }
            if (fields.Length is 4 or 5)
            {
                var draft = await service.GetListingDraftAsync(1, key, default);
                var expectedVersion = int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture);
                if (draft.TemplateVersion != expectedVersion || draft.Template?.Version != expectedVersion || initial != Guid.Parse(fields[3]))
                    throw new InvalidOperationException($"{code} 历史模板版本或已保存主图不一致");
                await CheckScreensAsync(initial, "");
                if (fields.Length == 5)
                {
                    var agreementField = Elements(editor).OfType<Label>().FirstOrDefault(label => label.Text == fields[4]);
                    if (draft.Template?.Agreement is null || agreementField is null)
                        throw new InvalidOperationException($"{code} 服务约定字段未按固定版本呈现");
                    var scroll = Elements(editor).OfType<ScrollView>().First();
                    await scroll.ScrollToAsync(agreementField, ScrollToPosition.Center, false);
                    await SaveScreenAsync(Path.Combine(evidence, code, "04-agreement.png"));
                }
                await File.AppendAllTextAsync(Path.Combine(evidence, "receipts.tsv"),
                    $"{code}\t{id}\t{expectedVersion}\t{initial:D}\t{gallery.Revision}\t{fields.ElementAtOrDefault(4)}\n");
                continue;
            }
            var target = gallery.Images.Single(image => !image.IsPrimary).ImageKey;
            var important = code is "G08" or "S25";
            if (important) await CheckScreensAsync(initial, "before-");

            var galleryButton = FindButton(editor, "编辑草稿图集");
            ((IButton)galleryButton).Clicked();
            await WaitAsync(() => navigation.CurrentPage != editor && FindButton(navigation.CurrentPage, "设为主图") is not null, $"{code}图集未加载");
            ((IButton)FindButton(navigation.CurrentPage, "设为主图")).Clicked();
            await WaitAsync(() => FindLabel(navigation.CurrentPage, "图集已保存。"), $"{code}主图未保存");
            var updated = await service.GetListingGalleryAsync(1, kind, id, default);
            if (updated.Images.Single(image => image.IsPrimary).ImageKey != target || updated.Revision <= gallery.Revision)
                throw new InvalidOperationException($"{code} did not persist the manually selected cover");
            await navigation.PopAsync();
            await CheckScreensAsync(target, "");
            await File.AppendAllTextAsync(Path.Combine(evidence, "receipts.tsv"), $"{code}\t{id}\t{initial:D}\t{target:D}\t{updated.Revision}\n");

            async Task CheckScreensAsync(Guid imageKey, string prefix)
            {
                var expected = SHA256.HashData(await service.GetListingImageAsync(1, kind, id, imageKey, false, default));
                var folder = Path.Combine(evidence, code);
                Directory.CreateDirectory(folder);
                await WaitAsync(() => editor.AcceptanceReady && FindImage(editor) is not null, $"{code}上架编辑未显示主图");
                await CheckImageAsync(editor, expected, code, "editor");
                await SaveScreenAsync(Path.Combine(folder, prefix + "01-editor.png"));
                ((IButton)FindButton(editor, "预览方卡和详情")).Clicked();
                await WaitAsync(() => navigation.CurrentPage != editor && FindImage(navigation.CurrentPage) is not null, $"{code}方卡未显示主图");
                var preview = navigation.CurrentPage;
                await CheckImageAsync(preview, expected, code, "card");
                await SaveScreenAsync(Path.Combine(folder, prefix + "02-square-card.png"));
                ((IButton)FindButton(preview, code.StartsWith('I') ? "信息详情" : "商品详情")).Clicked();
                await WaitAsync(() => FindImage(preview) is not null && FindButton(preview, "商汇方卡") is not null, $"{code}详情未显示主图");
                await CheckImageAsync(preview, expected, code, "detail");
                await SaveScreenAsync(Path.Combine(folder, prefix + "03-detail.png"));
                await navigation.PopAsync();
                await WaitAsync(() => editor.AcceptanceReady, $"{code}返回编辑未完成");
            }
        }
        await File.WriteAllTextAsync(Path.Combine(evidence, "done.txt"), "PASS");
    }

    private static async Task RunTrialAsync(NavigationPage navigation,Uri endpoint,string token,Guid draft,string code,Guid? quote,
        int quantity,byte[] expected,string folder)
    {
        using var customer=new HttpClient(new FixtureTransport(endpoint,token,commerce:true)){BaseAddress=endpoint,Timeout=TimeSpan.FromSeconds(25)};
        const string root="/api/hosted-shops/1/commerce";
        var fixedInspection=code=="S28";
        var offerPath=fixedInspection?$"{root}/repair-inspection/{draft:D}":$"{root}/listing-trials/{code}/{draft:D}";
        var quoteGroup=code=="S22"?"document-quotes":"occasion-quotes";
        var quotePath=quote is {} key?$"{root}/{quoteGroup}/{key:D}":null;
        ListingTrialOffer offer;
        if(fixedInspection)
        {
            var value=await customer.GetFromJsonAsync<JsonNode>(offerPath) ?? throw new InvalidOperationException("检测商品为空");
            offer=new(draft,value["title"]!.GetValue<string>(),value["revision"]!.GetValue<long>(),value["fee"]!.GetValue<decimal>(),
                $"{value["scope"]!.GetValue<string>()}\n{value["delivery"]!.GetValue<string>()}\n维修人工和配件另行确认付款。",
                null,null);
        }
        else
            offer=await customer.GetFromJsonAsync<ListingTrialOffer>(offerPath+(quote is {} q?$"?quoteKey={q:D}":""))
                ?? throw new InvalidOperationException("隔离商品为空");
        var bytes=await customer.GetByteArrayAsync(fixedInspection?offerPath+"/cover":$"{root}/sample-services/{code}/{draft:D}/cover");
        if(!SHA256.HashData(bytes).SequenceEqual(expected)) throw new InvalidOperationException($"{code} 买家主图与店铺草稿不同");
        var image=new Image{AutomationId="listing-draft-primary",Source=ImageSource.FromStream(()=>new MemoryStream(bytes)),
            WidthRequest=180,HeightRequest=180,Aspect=Aspect.AspectFill,HorizontalOptions=LayoutOptions.Start};
        var panel=new VerticalStackLayout{Padding=16,Spacing=10,MaximumWidthRequest=520};
        var scroll=new ScrollView{Content=panel};
        var page=new ContentPage{Title="隔离商汇",Content=scroll};
        var action=new Button{Text="查看商品详情"};
        var quantityUnit=code=="S29"?"件":"盘";
        var dishQuantity=code is "G08" or "S29"?new Stepper{Minimum=1,Maximum=code=="S29"?offer.MaxQuantity:20,Value=1,HorizontalOptions=LayoutOptions.Start}:null;
        var unit=code switch{"S32"=>"／次基础洗护","G08"=>"／盘","G09"=>"／套","G10"=>"／碗","G11"=>"／份","S29"=>"／件","S28"=>"／次检测",_=>" · 本单报价"};
        var price=BusinessPageTypography.Body($"¥{offer.Total:F2}{unit}");
        var detail=false;
        var approved=false;
        var recorded=false;
        ListingTrialOrder receipt=null;
        Exception failure=null;
        panel.Children.Add(image);
        panel.Children.Add(BusinessPageTypography.Section(offer.Title));
        panel.Children.Add(price);
        panel.Children.Add(action);
        action.Clicked+=async (_,_) =>
        {
            try
            {
                if(!detail)
                {
                    detail=true;
                    page.Title="商品详情";
                    image.WidthRequest=280;
                    image.HeightRequest=280;
                    panel.Children.Insert(3,BusinessPageTypography.Body(offer.Terms));
                    if(offer.PickupAt is {} pickup)
                        panel.Children.Insert(4,BusinessPageTypography.Body($"本店自取 · {pickup.ToOffset(TimeSpan.FromHours(8)):MM-dd HH:mm}"));
                    if(offer.AppointmentAt is {} appointment)
                        panel.Children.Insert(4,BusinessPageTypography.Body($"预约到店 · {appointment.ToOffset(TimeSpan.FromHours(8)):MM-dd HH:mm}"));
                    if(dishQuantity is not null)
                    {
                        var summary=BusinessPageTypography.Body($"购买 1 {quantityUnit} · 合计 ¥{offer.Total:F2}");
                        dishQuantity.ValueChanged+=(_,change)=>summary.Text=$"购买 {change.NewValue:F0} {quantityUnit} · 合计 ¥{offer.Total*(int)change.NewValue:F2}";
                        panel.Children.Insert(panel.Children.Count-1,summary);
                        panel.Children.Insert(panel.Children.Count-1,dishQuantity);
                    }
                    action.Text=quotePath is null?(code=="S29"?"确认洗护下单":code=="S32"?"确认档期并下单":fixedInspection?"仅下单上门检测":"确认自取下单"):code=="S21"?"确认报价并授权照护":"确认本单报价";
                    return;
                }
                action.IsEnabled=false;
                if(quotePath is not null && !approved)
                {
                    using var response=await customer.PostAsJsonAsync(quotePath+"/approve",new{expectedTotal=offer.Total});
                    response.EnsureSuccessStatusCode();
                    approved=true;
                    action.Text="按报价下单";
                    action.IsEnabled=true;
                    return;
                }
                var selectedQuantity=(int)(dishQuantity?.Value??1);
                var command=new ListingTrialCheckout(Guid.NewGuid(),offer.Revision,offer.Total*selectedQuantity,selectedQuantity,offer.AppointmentAt);
                using var checkout=fixedInspection
                    ?await customer.PostAsJsonAsync(offerPath+"/checkout",new{command.RequestId,command.ExpectedRevision,command.ExpectedTotal,
                        address="隔离测试地址，城北片区 10 号"})
                    :await customer.PostAsJsonAsync(quotePath is null?offerPath+"/checkout":quotePath+"/checkout",command);
                checkout.EnsureSuccessStatusCode();
                receipt=await checkout.Content.ReadFromJsonAsync<ListingTrialOrder>()
                    ?? throw new InvalidOperationException("下单未返回订单号");
                if(receipt.RequestId!=command.RequestId || receipt.Total!=command.ExpectedTotal)
                    throw new InvalidOperationException("下单回执与收到的报价不一致");
                panel.Children.Remove(action);
                if(dishQuantity is not null) panel.Children.Remove(dishQuantity);
                panel.Children.Add(BusinessPageTypography.Section("订单已创建"));
                var order=BusinessPageTypography.Body($"订单号 {receipt.RequestId:D} · 应付 ¥{receipt.Total:F2}");
                panel.Children.Add(order);
                await WaitAsync(()=>order.Handler is not null && order.Height>0,$"{code} 下单回执尚未呈现");
                await scroll.ScrollToAsync(order,ScrollToPosition.End,false);
                await File.WriteAllTextAsync(Path.Combine(folder,"order.json"),System.Text.Json.JsonSerializer.Serialize(new
                {
                    draftKey=draft,orderKey=receipt.RequestId,expectedRevision=command.ExpectedRevision,total=receipt.Total,quantity=selectedQuantity
                }));
                recorded=true;
            }
            catch(Exception error){failure=error;}
        };
        await navigation.PushAsync(page);
        await WaitAsync(()=>FindImage(page) is not null,$"{code}方卡主图未显示");
        await CheckImageAsync(page,expected,code,"buyer-card");
        await SaveScreenAsync(Path.Combine(folder,"02-square-card.png"));
        ((IButton)action).Clicked();
        if(dishQuantity is not null) dishQuantity.Value=quantity;
        else if(quantity!=1) throw new InvalidOperationException($"{code} 不支持购买多份");
        await CheckImageAsync(page,expected,code,"buyer-detail");
        await SaveScreenAsync(Path.Combine(folder,"03-detail.png"));
        await scroll.ScrollToAsync(action,ScrollToPosition.End,false);
        ((IButton)action).Clicked();
        if(quote is not null)
        {
            await WaitAsync(()=>approved || failure is not null,$"{code} 确认报价未完成");
            if(failure is not null) throw failure;
            ((IButton)action).Clicked();
        }
        await WaitAsync(()=>recorded || failure is not null,$"{code} 实际下单未完成");
        if(failure is not null) throw failure;
        await SaveScreenAsync(Path.Combine(folder,"04-order.png"),settleMilliseconds:700);
        await navigation.PopAsync();
        await WaitAsync(()=>navigation.CurrentPage is ShopListingTemplatesPage && FindImage(navigation.CurrentPage) is not null,$"{code}未返回编辑页");
    }

    private static async Task CheckImageAsync(Page page, byte[] expected, string code, string view)
    {
        var image = FindImage(page);
        if (image.Source is not StreamImageSource source)
            throw new InvalidOperationException($"{code} {view} has no stored primary image");
        await using var stream = await source.Stream(default);
        if (!(await SHA256.HashDataAsync(stream)).SequenceEqual(expected))
            throw new InvalidOperationException($"{code} {view} displayed a different primary image");
    }

    private static Window CreateNativeOrderWitnessDriver(Uri web,string[] config,string evidence)
    {
        var platform=new Uri(config[1]);
        if(!platform.IsLoopback||platform.Scheme!="http"||platform.Port<1024)throw new InvalidOperationException("Invalid isolated witness API.");
#if ANDROID
        Android.Webkit.WebView.SetWebContentsDebuggingEnabled(true);
#endif
        var contactId=Guid.Parse(config[5]);
        var merchant=config.Length>6&&config[6]=="merchant";
        var identity=new NativeWitnessIdentity(config[3],config[4]);
        var settings=new SettingsService();
        var customers=new CustomerContext(settings);
        customers.TrySetIdentity(customers.Current.Scope,identity.User);
        var service=new ShopRegistrationService(new HttpClient(new NativeWitnessTransport(web,platform)),settings,identity);
        Directory.CreateDirectory(evidence);
        var control=Path.Combine(evidence,"native-witness-command.json");
        var result=Path.Combine(evidence,"native-witness-result.json");
        var root=new ContentPage{Content=new Label{Text="隔离订单见证"}};
        var stack=new NavigationPage(root);
        string? portal=null;
        var started=false;
        root.Loaded+=async (_,_)=>
        {
            if(started)return;
            started=true;
            var sequence=0;
            while(true)
            {
                await Task.Delay(170);
                JsonObject? input;
                try {input=JsonNode.Parse(await File.ReadAllTextAsync(control))?.AsObject();}
                catch(Exception error) when(error is IOException or JsonException){continue;}
                var next=input?["seq"]?.GetValue<int>()??0;
                if(next<=sequence)continue;
                sequence=next;
                try
                {
                    var modal=stack.Navigation.ModalStack.LastOrDefault();
                    switch(input!["action"]!.GetValue<string>())
                    {
                        case "baseline":
                            var contact=(await service.ContactsAsync(default)).Single(row=>row.Id==contactId&&row.State=="Accepted");
                            await stack.Navigation.PushModalAsync(new PrivateContactPage(service,customers,customers.Current.Scope,contact));
                            break;
                        case "close":
                            await stack.Navigation.PopModalAsync();
                            break;
                        case "order":
                            await stack.PopToRootAsync(false);
                            var key=Guid.Parse(input["order"]!.GetValue<string>());
                            var rental=input["rental"]!.GetValue<bool>();
                            var model=new StoreCheckoutViewModel(null,null,null){IsOrdersMode=true,CurrentShop=new ShopDirectoryEntry(1,"隔离验收店","服务","隔离场地",merchant)};
                            model.Orders.Add(new StoreOrder(key,"隔离订单",200m,"CNY",1,0,DateTime.UtcNow,"{}") {IsRepair=!rental,CanOpenRepairWitness=!rental});
                            var orderPage=new NativeOrderEntryProbePage(model,uri=>{portal=uri.PathAndQuery;return Task.FromResult(true);},
                                ()=>Task.FromResult(key.ToString("D")),service,customers);
                            await stack.PushAsync(orderPage,false);
                            await ClickAsync(orderPage,rental?"rental-order-witness":merchant?"merchant-repair-order-witness":"repair-order-witness");
                            await WaitAsync(()=>stack.CurrentPage is NativeOrderWitnessPage,"原生订单见证未打开。");
                            break;
                        case "chat":
                            await ClickAsync(stack.CurrentPage,"order-witness-private");
                            await WaitAsync(()=>stack.Navigation.ModalStack.LastOrDefault() is PrivateContactPage,"原生私聊未打开。");
                            break;
                        case "contract":
                            await ClickAsync(stack.CurrentPage,"order-witness-contract");
                            await WaitAsync(()=>stack.Navigation.ModalStack.LastOrDefault() is ContractWitnessPage,"原生补充协议未打开。");
                            break;
                        case "sign":
                            Elements(modal!).OfType<CheckBox>().Single(box=>box.AutomationId=="order-contract-consent").IsChecked=true;
                            await ClickAsync(modal!,"发起并同意见证");
                            await WaitAsync(()=>Elements(modal!).OfType<Label>().Any(label=>label.Text?.StartsWith("待对方确认",StringComparison.Ordinal)==true),"原生协议未发起。");
                            break;
                        case "confirm-contract":
                            Elements(modal!).OfType<CheckBox>().Single(box=>box.AutomationId=="order-contract-consent").IsChecked=true;
                            await ClickAsync(modal!,"核对文件并同意见证");
                            await WaitAsync(()=>Elements(modal!).OfType<Label>().Any(label=>label.Text?.StartsWith("已见证",StringComparison.Ordinal)==true),"原生对方协议未确认。");
                            break;
                        case "attach":
                            portal=null;
                            await ClickAsync(stack.CurrentPage,"order-witness-apply");
                            await WaitAsync(()=>portal is not null,"原生见证未带入订单。");
                            break;
                        case "screenshot":
                            var name=Path.GetFileName(input["name"]!.GetValue<string>());
                            await SaveScreenAsync(Path.Combine(evidence,name),850);
                            break;
                    }
                    await File.WriteAllTextAsync(result,JsonSerializer.Serialize(new{seq=sequence,portal}));
                }
                catch(Exception error)
                {await File.WriteAllTextAsync(result,JsonSerializer.Serialize(new{seq=sequence,error=error.Message}));}
            }
        };
        return new Window(stack){Title="街商汇 · 原生订单见证验收"};

        static async Task ClickAsync(Page page,string identifier)
        {
            Button? Find()=>Elements(page).OfType<Button>().FirstOrDefault(button=>button.IsEnabled&&button.IsVisible&&
                (button.AutomationId==identifier||button.Text==identifier));
            await WaitAsync(()=>Find() is not null,"找不到可用操作 "+identifier);
            ((IButton)Find()!).Clicked();
        }
    }

    private sealed class NativeWitnessTransport(Uri web,Uri platform) : DelegatingHandler(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false})
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path=request.RequestUri!.PathAndQuery;
            if(path.StartsWith("/platform-admin-api/",StringComparison.Ordinal))path=path["/platform-admin-api".Length..];
            if(path.StartsWith("/api/isolated-rental/1/",StringComparison.Ordinal))request.RequestUri=new Uri(web,path);
            else if(path.StartsWith("/api/messages/chats/",StringComparison.Ordinal)||
                path.StartsWith("/api/hosted-shops/1/commerce/repair-orders/",StringComparison.Ordinal)||
                path.StartsWith("/api/hosted-shops/1/api/repair/orders/",StringComparison.Ordinal))request.RequestUri=new Uri(platform,path);
            else throw new InvalidOperationException("Native witness acceptance request is outside its fixture.");
            return base.SendAsync(request,ct);
        }
    }

    private sealed class NativeWitnessIdentity(string subject,string token) : IIdentityService
    {
        internal eShop.ClientApp.Models.User.UserInfo User {get;}=new(){UserId=subject,PreferredUsername="隔离设备",Roles=["Registered"]};
        public bool HasRegisteredAccountForMachine=>true;
        public void MarkRegisteredAccountForMachine() { }
        public Task<bool> SignInAsync()=>Task.FromResult(true);
        public Task<bool> SignInAsync(string userName,string password)=>SignInAsync();
        public Task<bool> SignOutAsync()=>Task.FromResult(true);
        public Task<string> GetAuthTokenAsync()=>Task.FromResult(token);
        public Task<eShop.ClientApp.Models.User.UserInfo> GetUserInfoAsync()=>Task.FromResult(User);
        public Task RefreshSessionAsync()=>Task.CompletedTask;
        public Task<bool> SendHeartbeatAsync(string errorReport=null,CancellationToken cancellationToken=default)=>Task.FromResult(true);
    }

    private static Window CreateOrderWitnessEntryProbe(string[] parameters,string evidence)
    {
        if(parameters is not [_,var rentalText,var repairText]||!Guid.TryParse(rentalText,out var rental)||!Guid.TryParse(repairText,out var repair))
            throw new InvalidOperationException("Both isolated order identifiers are required.");
        Directory.CreateDirectory(evidence);
        var model=new StoreCheckoutViewModel(null,null,null)
        {
            IsOrdersMode=true, CurrentShop=new ShopDirectoryEntry(1,"隔离验收店","服务","隔离场地",false)
        };
        model.Orders.Add(new StoreOrder(repair,"S04 隔离订单",200m,"CNY",1,0,DateTime.UtcNow,"{}")
            {IsRepair=true,CanOpenRepairWitness=true});
        var navigation=new List<string>();
        var page=new NativeOrderEntryProbePage(model,uri=>
        {
            navigation.Add(uri.AbsolutePath);
            return Task.FromResult(true);
        },()=>Task.FromResult(rental.ToString("D")));
        var started=false;
        page.Loaded+=async (_,_)=>
        {
            if(started)return;
            started=true;
            try
            {
                Button? Entry(string id)=>Elements(page).OfType<Button>().SingleOrDefault(button=>button.AutomationId==id&&button.IsVisible);
                await WaitAsync(()=>Entry("repair-order-witness") is not null&&Entry("rental-order-witness") is not null,"正式订单见证入口未显示。");
                await SaveScreenAsync(Path.Combine(evidence,"native-order-entries.png"),500);
                ((IButton)Entry("rental-order-witness")!).Clicked();
                await WaitAsync(()=>navigation.Count==1,"租赁订单入口未打开。");
                ((IButton)Entry("repair-order-witness")!).Clicked();
                await WaitAsync(()=>navigation.Count==2,"维修订单入口未打开。");
                if(!navigation.SequenceEqual(new[] {eShop.Chat.OrderWitnessRoutes.Rental(1,rental),eShop.Chat.OrderWitnessRoutes.Repair(1,repair)}))
                    throw new InvalidOperationException("原生订单入口未传递正确的店铺或订单。");
                await File.WriteAllTextAsync(Path.Combine(evidence,"native-order-entries.json"),JsonSerializer.Serialize(navigation));
            }
            catch(Exception error){await File.WriteAllTextAsync(Path.Combine(evidence,"error.txt"),error.ToString());}
        };
        return new Window(page){Title="街商汇 · 隔离订单入口验收"};
    }

    private sealed class NativeOrderEntryProbePage(StoreCheckoutViewModel model,Func<Uri,Task<bool>> open,Func<Task<string>> ask,
        ShopRegistrationService? service=null,CustomerContext? customers=null)
        : StoreCheckoutView(model,service,open,ask,customers,ask)
    {
        protected override bool InitializeViewModelOnAppearing=>false;
        protected override bool RefreshCurrencyOnAppearing=>false;
    }

    private static async Task SaveScreenAsync(string file,int settleMilliseconds=180)
    {
        await Task.Delay(settleMilliseconds);
        var capture = await Screenshot.Default.CaptureAsync();
        await using var input = await capture.OpenReadAsync(ScreenshotFormat.Png);
        await using var output = File.Create(file);
        await input.CopyToAsync(output);
    }

    private static async Task WaitAsync(Func<bool> ready, string failure)
    {
        for (var attempt = 0; attempt < 240; attempt++)
        {
            if (ready()) return;
            await Task.Delay(75);
        }
        throw new InvalidOperationException(failure);
    }

    private static Button FindButton(Page page, string text) => Elements(page).OfType<Button>().FirstOrDefault(button=>button.Text==text);
    private static bool FindLabel(Page page, string text) => Elements(page).OfType<Label>().Any(label=>label.Text==text);
    private static Image FindImage(Page page) => Elements(page).OfType<Image>().FirstOrDefault(image=>image.AutomationId=="listing-draft-primary");
    private static IEnumerable<IVisualTreeElement> Elements(IVisualTreeElement root)
    {
        yield return root;
        foreach (var child in root.GetVisualChildren())
        foreach (var element in Elements(child))
            yield return element;
    }

    private sealed class FixtureTransport(Uri endpoint, string token,bool commerce=false,bool fulfillment=false,bool information=false) : DelegatingHandler(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri.PathAndQuery;
            const string gatewayPrefix="/platform-admin-api";
            if((fulfillment || information) && path.StartsWith(gatewayPrefix+"/",StringComparison.Ordinal))
                path=path[gatewayPrefix.Length..];
            if(fulfillment && path=="/api/shops/directory?history=true" && request.Method==HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content=JsonContent.Create(new[]
                    { new ShopDirectoryEntry(1,"隔离验收店铺","上门照护","",false) }) });
            const string root="/api/hosted-shops/1/commerce/";
            var documentSettlement=request.Method==HttpMethod.Post &&
                (path.StartsWith(root+"document-orders/",StringComparison.Ordinal) && path.EndsWith("/settle",StringComparison.Ordinal)
                 || path.StartsWith("/api/hosted-shops/1/api/document-review/",StringComparison.Ordinal) && path.EndsWith("/resolve",StringComparison.Ordinal));
            var allowed=information
                ? path == "/api/local-listings" || path.StartsWith("/api/local-listings/", StringComparison.Ordinal)
                    || path.StartsWith("/api/local-listings?", StringComparison.Ordinal)
                    || path.StartsWith("/fixture/information/clock?", StringComparison.Ordinal)
                : fulfillment
                ? path==root+"orders" && request.Method==HttpMethod.Get
                    || documentSettlement
                    || path.StartsWith(root+"occasion-orders/",StringComparison.Ordinal)
                    || path.StartsWith(root+"occasion-quotes/",StringComparison.Ordinal)
                    || path.StartsWith(root+"document-quotes/",StringComparison.Ordinal)
                    || path.StartsWith(root+"document-orders/",StringComparison.Ordinal) && path.Contains("/deliveries/",StringComparison.Ordinal)
                    || path.StartsWith(root+"listing-trials/S22/",StringComparison.Ordinal) && path.Contains("/recording",StringComparison.Ordinal)
                    || path.StartsWith(root+"payment/",StringComparison.Ordinal)
                    || path.StartsWith(root+"orders/",StringComparison.Ordinal) && path.Contains("/dispute",StringComparison.Ordinal)
                    || path.StartsWith("/api/hosted-shops/1/api/occasion/orders/",StringComparison.Ordinal)
                    || path.StartsWith("/api/hosted-shops/1/api/repair-refunds/",StringComparison.Ordinal)
                    || path.StartsWith("/api/hosted-shops/1/api/delegation-assigned/",StringComparison.Ordinal)
                    || path.StartsWith("/api/hosted-shops/1/api/occasion-review/",StringComparison.Ordinal)
                    || path.StartsWith("/api/hosted-shops/1/api/order-dispute",StringComparison.Ordinal)
                    || path.StartsWith("/fixture/fulfillment-clock?at=", StringComparison.Ordinal)
                : commerce
                ? path.StartsWith(root+"listing-trials/",StringComparison.Ordinal)
                    || path.StartsWith(root+"repair-inspection/",StringComparison.Ordinal)
                    || path.StartsWith(root+"sample-services/",StringComparison.Ordinal)
                    || path.StartsWith(root+"occasion-quotes/",StringComparison.Ordinal)
                    || path.StartsWith(root+"document-quotes/",StringComparison.Ordinal)
                : path.StartsWith("/platform-admin-api/api/hosted-shops/1/api/listing-templates", StringComparison.Ordinal);
            if (!allowed) throw new InvalidOperationException("The acceptance transport only allows the scoped fixture endpoints.");
            request.RequestUri = new Uri(endpoint, path);
            request.Headers.Authorization = new("Bearer", token);
            return base.SendAsync(request, ct);
        }
    }
}
#endif
