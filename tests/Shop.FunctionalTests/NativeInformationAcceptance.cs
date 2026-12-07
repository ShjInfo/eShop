#if ESHOP_LISTING_ACCEPTANCE
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.Chat;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.LocalCommerce;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views.Development;

internal static partial class NativeListingAcceptance
{
    private static Window CreatePlatformConsumptionProbe(string evidence)
    {
        Directory.CreateDirectory(evidence);
        var identity = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "calendar-isolated");
        var settings = new SettingsService();
        var customers = new CustomerContext(settings);
        customers.TrySetIdentity(customers.Current.Scope, identity.User);
        var fixture = new PlatformConsumptionFixture();
        var service = new ShopRegistrationService(new HttpClient(fixture), settings, identity);
        var overview = new ContentPage { Title = "我的" };
        var navigation = new NavigationPage(overview);
        var page = new PlatformConsumptionPage(customers, customers.Current.Scope, service);
        var started = false;
        overview.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                await navigation.PushAsync(page);
                await WaitAsync(() => FindLabel(page, "¥20.00") && FindLabel(page, "USD 8.00"), "平台消费未按币种显示。");
                var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
                var day = $"LedgerCalendarDay_{new DateOnly(now.Year, now.Month, 1):yyyyMMdd}";
                ((IButton)Elements(page).OfType<Button>().Single(button => button.AutomationId == day)).Clicked();
                await WaitAsync(() => FindLabel(page, "隔离样店 · PAPER-A · 支出"), "选日后未显示原单编号。");
                await SaveScreenAsync(Path.Combine(evidence, "01-current-month.png"), 650);
                ((IButton)FindButton(page, "上月")!).Clicked();
                await WaitAsync(() => FindLabel(page, "-¥7.00"), "未按另一月份显示退款。");
                await SaveScreenAsync(Path.Combine(evidence, "02-refund.png"), 650);

                fixture.DelayNext = true;
                ((IButton)FindButton(page, "下月")!).Clicked();
                await WaitAsync(() => fixture.Pending is not null, "未发起月份读取。");
                var alternate = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "calendar-other");
                customers.TrySetIdentity(customers.Current.Scope, alternate.User);
                fixture.Pending!.SetResult();
                await WaitAsync(() => FindLabel(page, "账号已切换，请返回「我的」重新打开。"), "换号未清除平台消费。");
                await SaveScreenAsync(Path.Combine(evidence, "03-account-switch.png"), 650);
                if (FindLabel(page, "¥20.00") || FindLabel(page, "USD 8.00") || FindLabel(page, "-¥7.00"))
                    throw new InvalidOperationException("换号后出现旧账号的迟到数据。");
                ((IButton)FindButton(page, "关闭平台消费")!).Clicked();
                await WaitAsync(() => navigation.CurrentPage == overview, "关闭后未返回原概览。");
                if (fixture.Reads != 3)
                    throw new InvalidOperationException("关闭后未返回原概览，或发出了额外请求。");
                await File.WriteAllTextAsync(Path.Combine(evidence, "platform-consumption-passed.txt"),
                    "平台消费两种币种、跨月退款、换号丢弃迟到响应及关闭全部通过。");
            }
            catch (Exception error) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), error.ToString()); }
        };
        return new Window(navigation) { Title = "隔离验收 · 平台消费" };
    }

    private sealed class PlatformConsumptionFixture : HttpMessageHandler
    {
        internal int Reads { get; private set; }
        internal bool DelayNext { get; set; }
        internal TaskCompletionSource? Pending { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Get || !request.RequestUri!.AbsolutePath.EndsWith("/api/pos-orders/consumption-calendar", StringComparison.Ordinal))
                throw new InvalidOperationException("平台消费发出了非只读请求或访问了小账本。");
            var sequence = ++Reads;
            if (DelayNext)
            {
                DelayNext = false;
                Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await Pending.Task;
            }
            var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            var month = new DateOnly(now.Year, now.Month, 1);
            eShop.Shop.API.PlatformConsumptionEntry[] rows = sequence == 2
                ? [new(month.AddMonths(-1), true, "CNY", 7m, "隔离样店", "PAPER-OLDER")]
                : [new(month, false, "CNY", 20m, "隔离样店", "PAPER-A"), new(month, false, "USD", 8m, "隔离样店", "PAPER-B")];
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new eShop.Shop.API.PlatformConsumptionMonth(true, rows)) };
        }
    }

    private static Window CreateRepeatPurchaseProbe(string evidence)
    {
        Directory.CreateDirectory(evidence);
        var settings = new SettingsService();
        var identity = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "repeat-purchase-isolated");
        var customers = new CustomerContext(settings);
        customers.TrySetIdentity(customers.Current.Scope, identity.User);
        var shops = new ShopContext(null, customers);
        var fixture = new RepeatPurchaseFixture();
        var service = new ShopRegistrationService(new HttpClient(fixture), settings, identity);
        var opened = new ViewModels.StoreCheckoutViewModel(service, null, null)
        {
            IsOrdersMode = true, CurrentShop = fixture.Shop
        };
        opened.Orders.Add(fixture.History);
        var history = new RepeatOrderEntryProbe(opened, service, initialize: false);
        var shell = new Shell { FlyoutBehavior = FlyoutBehavior.Disabled };
        shell.Items.Add(new ShellContent { Title = "店铺订单", Route = "History", Content = history });
        Routing.RegisterRoute("RepeatPurchase", new RepeatPurchaseProbeRoute(service, customers, shops));
        Routing.RegisterRoute("StoreCheckout", new RepeatCheckoutProbeRoute(service, identity, customers));

        var started = false;
        history.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                await WaitAsync(() => Elements(history).OfType<Button>().Any(item =>
                    item.AutomationId == "repeat-purchase-order" && item.IsVisible), "订单没有按上次清单选购入口。");
                await SaveScreenAsync(Path.Combine(evidence, "01-history.png"), 650);
                var entry = Elements(history).OfType<Button>().Single(item => item.AutomationId == "repeat-purchase-order");
                ((IButton)entry).Clicked();
                await WaitAsync(() => shell.CurrentPage is RepeatPurchasePage page && FindLabel(page, "G01 加量装抽纸 × 2")
                    && FindButton(page, "确认将可购项加入本店购物车") is { IsVisible: true, IsEnabled: true }, "未看到逐项复核及确认入口。");
                var review = shell.CurrentPage;
                bool Has(string text) => Elements(review).OfType<Label>().Any(label => label.Text?.Contains(text, StringComparison.Ordinal) == true);
                if (new[] { "价格已变", "商品已下架", "库存不足", "09:00–17:00", "现有规格与原单不同" }.Any(text => !Has(text))
                    || fixture.Merges != 0 || fixture.Checkouts != 0)
                    throw new InvalidOperationException("预览项目不完整，或查看已写入购物车或下单。");
                await SaveScreenAsync(Path.Combine(evidence, "02-review.png"), 650);
                fixture.AllSoldOut = true;
                ((IButton)FindButton(review, "重新核对清单")!).Clicked();
                await WaitAsync(() => Has("G01 常规装已缺货") &&
                    FindButton(review, "确认将可购项加入本店购物车") is { IsVisible: false, IsEnabled: false },
                    "全部缺货时仍允许确认加购。");
                if (fixture.Confirmations != 0 || fixture.Merges != 0 || fixture.Checkouts != 0)
                    throw new InvalidOperationException("缺货预览发出了写入请求。");
                await SaveScreenAsync(Path.Combine(evidence, "03-all-sold-out.png"), 650);
                fixture.AllSoldOut = false;
                ((IButton)FindButton(review, "重新核对清单")!).Clicked();
                await WaitAsync(() => FindButton(review, "确认将可购项加入本店购物车") is { IsVisible: true, IsEnabled: true }, "恢复库存后没有更新清单。");
                fixture.Changed = true;
                ((IButton)FindButton(review, "确认将可购项加入本店购物车")!).Clicked();
                await WaitAsync(() => Has("请重新核对清单"), "未拦截清单预览后的价格变化。");
                if (fixture.Confirmations != 1 || fixture.Merges != 0 || fixture.Checkouts != 0)
                    throw new InvalidOperationException("过期预览不应写入购物车或下单。");
                await SaveScreenAsync(Path.Combine(evidence, "04-reconfirmation-required.png"), 650);
                ((IButton)FindButton(review, "重新核对清单")!).Clicked();
                await WaitAsync(() => FindButton(review, "确认将可购项加入本店购物车") is { IsVisible: true, IsEnabled: true }, "检查最新清单失败。");
                if (fixture.Confirmations != 1 || fixture.Merges != 0 || fixture.Checkouts != 0)
                    throw new InvalidOperationException("刷新清单后未经再次确认便尝试加购。");
                ((IButton)FindButton(review, "确认将可购项加入本店购物车")!).Clicked();
                await WaitAsync(() => shell.CurrentPage is StoreCheckoutView page &&
                    page.BindingContext is ViewModels.StoreCheckoutViewModel vm &&
                    vm.CurrentShop?.Id == 10 && vm.Cart is { Items.Count: 1 } cart &&
                    cart.Items.Single() is { Name: "G01 常规装抽纸", UnitPrice: 16, Quantity: 1 },
                    "确认后未仅以当前价格加购有货的 G01 抽纸，或打开了错误店铺。");
                if (fixture.Confirmations != 2 || fixture.Merges != 1 || fixture.Checkouts != 0)
                    throw new InvalidOperationException("再次确认仅应合并本店购物车一次。");
                await SaveScreenAsync(Path.Combine(evidence, "05-cart.png"), 650);
                await shell.GoToAsync("..");
                await WaitAsync(() => shell.CurrentPage is RepeatPurchasePage page && FindLabel(page, "G01 加量装抽纸 × 2"),
                    "未恢复清单页面。");
                var previous = shell.CurrentPage;
                var previews = fixture.Previews;
                var other = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "repeat-purchase-foreign");
                customers.TrySetIdentity(customers.Current.Scope, other.User);
                await WaitAsync(() => FindLabel(previous, "账号或店铺已切换，请从当前订单重新打开清单。")
                    && !FindLabel(previous, "G01 加量装抽纸 × 2") && !FindLabel(previous, "G01 常规装抽纸 × 1")
                    && FindButton(previous, "确认将可购项加入本店购物车") is { IsVisible: false }, "切换账号未清除旧清单。");
                ((IButton)FindButton(previous, "重新核对清单")!).Clicked();
                await SaveScreenAsync(Path.Combine(evidence, "06-account-switch.png"), 650);
                if (fixture.Previews != previews || fixture.Confirmations != 2 || fixture.Merges != 1 || fixture.Checkouts != 0)
                    throw new InvalidOperationException("换号后旧清单发出了读取或写入请求。");
                await File.WriteAllLinesAsync(Path.Combine(evidence, "repeat-purchase-passed.txt"),
                    ["G01 抽纸隔离原生验收通过。", "缺货：全部缺货时无加购入口；混合清单仅加购有货的常规装。",
                     "重新确认：旧确认冲突，刷新不加购，重新确认后仅加购一次，当前单价 16。",
                     "账号隔离：切换后移除旧数据；旧页重试未向夹具发出请求。",
                     $"order={fixture.History.RequestId:D}; confirmations={fixture.Confirmations}; merges={fixture.Merges}; checkouts={fixture.Checkouts}"]);
            }
            catch (Exception error) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), error.ToString()); }
        };
        return new Window(shell) { Title = "隔离验收 · 按上次清单选购" };
    }

    private sealed class RepeatOrderEntryProbe(ViewModels.StoreCheckoutViewModel model, ShopRegistrationService service, bool initialize)
        : StoreCheckoutView(model, service, _ => Task.FromResult(true), null)
    {
        protected override bool InitializeViewModelOnAppearing => initialize;
        protected override bool RefreshCurrencyOnAppearing => false;
    }

    private sealed class RepeatPurchaseProbeRoute(ShopRegistrationService service, CustomerContext customers, ShopContext shops) : RouteFactory
    {
        public override Element GetOrCreate() => new RepeatPurchasePage(service, customers, shops);
        public override Element GetOrCreate(IServiceProvider services) => GetOrCreate();
    }

    private sealed class RepeatCheckoutProbeRoute(ShopRegistrationService service, NativeWitnessIdentity identity, CustomerContext customers, eShop.ClientApp.Services.IDialogService? dialogs = null) : RouteFactory
    {
        public override Element GetOrCreate() => new RepeatOrderEntryProbe(
            new ViewModels.StoreCheckoutViewModel(service, dialogs, null, identity, customers: customers), service, initialize: true);
        public override Element GetOrCreate(IServiceProvider services) => GetOrCreate();
    }

    private sealed class RepeatPurchaseFixture : HttpMessageHandler
    {
        private readonly Guid _order = Guid.NewGuid();
        private readonly Guid _paper = Guid.NewGuid();
        internal int Previews { get; private set; }
        internal int Confirmations { get; private set; }
        internal int Merges { get; private set; }
        internal int Checkouts { get; private set; }
        internal bool Changed { get; set; }
        internal bool AllSoldOut { get; set; }
        internal ShopDirectoryEntry Shop { get; } = new(10, "隔离试点店", "G01 家清纸品", "试点街", false);
        internal eShop.StoreCommerce.StoreOrder History => new(_order, "WK05-G01-HISTORY", 20, "CNY", 6, 2, DateTime.UtcNow, "{}")
        { CanRepeatPurchase = true };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/shops/directory", StringComparison.Ordinal))
                return Json(new[] { Shop });
            if (path.EndsWith("/api/public/mall/shops/10/bundles", StringComparison.Ordinal))
                return Json(Array.Empty<eShop.StoreCommerce.StoreBundleOption>());
            if (path.EndsWith($"/api/hosted-shops/10/commerce/orders/{_order:D}/repeat-purchase", StringComparison.Ordinal))
            {
                var token = Changed ? "new-review" : "old-review";
                if (request.Method == HttpMethod.Post)
                {
                    Confirmations++;
                    var input = await request.Content!.ReadFromJsonAsync<eShop.StoreCommerce.RepeatPurchaseConfirmation>(ct);
                    if (AllSoldOut || input?.Confirmation != token || Merges > 0)
                        return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { detail = "商品或购物车已变化，请重新核对清单。" }) };
                    Merges++;
                    return Json(true);
                }
                Previews++;
                return Json(new eShop.StoreCommerce.RepeatPurchasePreview(_order, "WK05-G01-HISTORY", 10, Shop.Name,
                    "CNY", "CNY", "营业中", "营业时段 09:00–17:00", "配送", AllSoldOut ? null : token,
                    [
                        new(1, "G01 常规装抽纸", 1, 10, Changed ? 16 : 15, AllSoldOut ? 0 : 12, "一提", "一提", null, null,
                            AllSoldOut ? "G01 常规装已缺货。" : null),
                        new(2, "G01 加量装抽纸", 2, 3, 4, 0, "一提", "一提", null, null, "库存不足。"),
                        new(3, "下架商品", 1, 2, null, null, "常规规格", "", null, null, "商品已下架。"),
                        new(4, "规格变化商品", 1, 5, 5, 3, "小包", "家庭包", null, null, "现有规格与原单不同，请重新选择。")
                    ]));
            }
            if (path.EndsWith("/api/hosted-shops/10/commerce/cart", StringComparison.Ordinal))
                return Json(new eShop.StoreCommerce.StoreCart(Merges, "CNY", Merges == 0 ? [] :
                    [new(1, _paper, "G01 常规装抽纸", 16, 1, 12, true, false, true)]));
            if (path.EndsWith("/api/hosted-shops/10/commerce/orders", StringComparison.Ordinal))
                return Json(new[] { History });
            if (path.EndsWith("/api/hosted-shops/10/commerce/checkout", StringComparison.Ordinal))
                Checkouts++;
            return new(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }

    private static Window CreateTradeReminderProbe(string evidence)
    {
        Directory.CreateDirectory(evidence);
        var settings = new SettingsService();
        var buyer = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "trade-isolated-buyer");
        var other = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "trade-isolated-other");
        var customers = new CustomerContext(settings);
        customers.TrySetIdentity(customers.Current.Scope, buyer.User);
        var fixture = new TradeReminderFixture();
        var service = new ShopRegistrationService(new HttpClient(fixture), settings, buyer);
        var shops = new ShopContext(null, customers);
        var profile = new CommunityProfileProbe(shops, customers, settings, service);
        var shell = new Shell { FlyoutBehavior = FlyoutBehavior.Disabled };
        shell.Items.Add(new ShellContent { Title = "我的", Route = "Profile", Content = profile });
        Routing.RegisterRoute("TradeReminders", new TradeReminderProbeRoute(service, customers));

        var started = false;
        profile.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                var nav = Elements(profile).OfType<Button>().First(button => button.AutomationId == "ProfileNav_trade-reminders");
                ((IButton)nav).Clicked();
                await WaitAsync(() => FindButton(profile, "打开交易提醒") is not null, "缺少「我的」交易提醒入口。");
                ((IButton)FindButton(profile, "打开交易提醒")!).Clicked();
                await WaitAsync(() => shell.CurrentPage is TradeReminderPage page && FindLabel(page, "退款进度"), "交易提醒未显示。");
                var reminders = shell.CurrentPage;
                string[] titles = ["可自提", "预约有变", "退款进度"];
                if (titles.Any(title => !FindLabel(reminders, title)) ||
                    !FindLabel(reminders, "支付渠道已确认退款处理成功，到账情况请核对原付款账户。"))
                    throw new InvalidOperationException("三类提醒或退款回执文案不完整。");
                await SaveScreenAsync(Path.Combine(evidence, "01-feed.png"), 500);
                ((IButton)FindButton(reminders, "查看订单 PILOT-51")!).Clicked();
                await WaitAsync(() => shell.CurrentPage is TradeReminderOrderPage page && FindLabel(page, "PILOT-51"),
                    "通知未打开本人对应订单。");
                await SaveScreenAsync(Path.Combine(evidence, "02-order.png"), 500);
                await shell.CurrentPage.Navigation.PopAsync();
                await WaitAsync(() => shell.CurrentPage is TradeReminderPage page && FindLabel(page, "可自提"), "回到交易提醒失败。");
                reminders = shell.CurrentPage;

                var options = "设备系统通知未启用，站内仍可用";
                ((IButton)FindButton(reminders, "开启系统通知")!).Clicked();
                await WaitAsync(() => FindButton(reminders, "关闭系统通知") is not null ||
                    FindLabel(reminders, "当前设备未授权或无法显示系统通知，仍可查看站内提醒。"),
                    "设备通知能力没有明确反馈。");
                if (FindButton(reminders, "关闭系统通知") is { } off)
                {
                    fixture.AddNewReminder = true;
                    ((IButton)FindButton(reminders, "刷新")!).Clicked();
                    await WaitAsync(() => FindLabel(reminders, "支付渠道已受理退款请求，正在处理。"),
                        "开启设备通知时没有刷新新提醒。");
                    ((IButton)off).Clicked();
                    await WaitAsync(() => FindLabel(reminders, "系统通知已关闭，仍可刷新查看站内提醒。") &&
                        FindLabel(reminders, "可自提"), "关闭系统通知导致站内提醒不可用。");
                    options = "设备系统通知可开启和关闭，关闭后仍可查看站内提醒";
                }
                fixture.Delay = true;
                ((IButton)FindButton(reminders, "刷新")!).Clicked();
                await fixture.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(8));
                customers.TrySetIdentity(customers.Current.Scope, other.User);
                fixture.Resume.TrySetResult();
                await WaitAsync(() => FindLabel(reminders, "账号或后端已切换，请重新打开交易提醒。") &&
                    FindButton(reminders, "查看订单 PILOT-51") is null, "切换账号后旧提醒仍可查看。");
                await SaveScreenAsync(Path.Combine(evidence, "03-account-switch.png"), 500);
                await File.WriteAllTextAsync(Path.Combine(evidence, "trade-reminders-passed.txt"),
                    $"三类提醒、本人订单、账号切换及迟到响应通过。{options}。");
            }
            catch (Exception error) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), error.ToString()); }
        };
        return new Window(shell) { Title = "隔离验收 · 交易提醒" };
    }

    private sealed class TradeReminderProbeRoute(ShopRegistrationService service, CustomerContext customers) : RouteFactory
    {
        public override Element GetOrCreate() => new TradeReminderPage(service, customers);
        public override Element GetOrCreate(IServiceProvider services) => GetOrCreate();
    }

    private sealed class TradeReminderFixture : HttpMessageHandler
    {
        private readonly Guid _order = Guid.NewGuid();
        private readonly Guid _ready = Guid.NewGuid();
        private readonly Guid _booking = Guid.NewGuid();
        private readonly Guid _refund = Guid.NewGuid();
        internal bool AddNewReminder { get; set; }
        internal bool Delay { get; set; }
        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var now = DateTime.UtcNow;
            if (path.EndsWith("/api/trade-reminders", StringComparison.Ordinal))
            {
                if (Delay)
                {
                    Delay = false;
                    ReadStarted.TrySetResult();
                    await Resume.Task;
                }
                List<eShop.StoreCommerce.TradeReminder> items =
                [
                    new("pickup-ready", _ready, 10, _order, "PILOT-51", now, null, null),
                    new("booking-proposed", _booking, 10, _order, "PILOT-51", now, now.AddDays(1), now.AddDays(1).AddHours(1)),
                    new("refund-confirmed", _refund, 10, _order, "PILOT-51", now, null, null)
                ];
                if (AddNewReminder) items.Insert(0, new("refund-processing", _refund, 10, _order, "PILOT-51", now, null, null));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new eShop.StoreCommerce.TradeReminderFeed(true, false, items.ToArray())) };
            }
            if (path.EndsWith($"/api/hosted-shops/10/commerce/orders/{_order:D}", StringComparison.Ordinal))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new eShop.StoreCommerce.StoreOrder(_order, "PILOT-51", 20, "CNY", 2, 2, now, "{}")) };
            if (path.EndsWith("/api/community-captains/access", StringComparison.Ordinal))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { admin = false, captain = false }) };
            return new(HttpStatusCode.NotFound);
        }
    }

    private static Window CreateCustomerCommunityServiceProbe(string evidence)
    {
        Directory.CreateDirectory(evidence);
        var settings = new SettingsService();
        var identity = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "community-isolated-member");
        var stranger = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "community-isolated-stranger");
        var customers = new CustomerContext(settings);
        customers.TrySetIdentity(customers.Current.Scope, identity.User);
        var fixture = new CommunityServiceFixture();
        var service = new ShopRegistrationService(new HttpClient(fixture), settings, identity);
        var shops = new ShopContext(null, customers);
        var profile = new CommunityProfileProbe(shops, customers, settings, service);
        var shell = new Shell { FlyoutBehavior = FlyoutBehavior.Disabled };
        shell.Items.Add(new ShellContent { Title = "我的", Route = "Profile", Content = profile });
        Routing.RegisterRoute("CommunityService", new CommunityServiceRoute(service, customers));

        var started = false;
        profile.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                var nav = Elements(profile).OfType<Button>().First(button => button.AutomationId == "ProfileNav_community");
                ((IButton)nav).Clicked();
                await WaitAsync(() => FindButton(profile, "打开本小区服务") is not null, "缺少「我的」小区服务入口。");
                await SaveScreenAsync(Path.Combine(evidence, "01-profile.png"));
                ((IButton)FindButton(profile, "打开本小区服务")!).Clicked();
                await WaitAsync(() => shell.CurrentPage is CommunityServiceView page && FindButton(page, "提交给本小区团长") is not null,
                    "小区服务路由未显示团长和表单。");
                var page = shell.CurrentPage;
                if (!Elements(page).OfType<Label>().Any(label => label.Text?.Contains("09:00—17:00") == true))
                    throw new InvalidOperationException("缺少团长办公时间。");
                await SaveScreenAsync(Path.Combine(evidence, "02-office.png"));

                Elements(page).OfType<Entry>().Single().Text = "隔离测试事项";
                Elements(page).OfType<Editor>().Single().Text = "隔离测试说明";
                ((IButton)FindButton(page, "提交给本小区团长")!).Clicked();
                await WaitAsync(() => FindLabel(page, "咨询 · 隔离测试事项 · 待受理"), "提交后未显示待受理事项。");
                fixture.Accept();
                ((IButton)FindButton(page, "刷新")!).Clicked();
                await WaitAsync(() => FindLabel(page, "咨询 · 隔离测试事项 · 办理中"), "刷新后未读取团长办理进度。");
                await SaveScreenAsync(Path.Combine(evidence, "03-progress.png"));

                fixture.DelayNextRead = true;
                ((IButton)FindButton(page, "刷新")!).Clicked();
                await fixture.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                customers.TrySetIdentity(customers.Current.Scope, stranger.User);
                fixture.ResumeRead.TrySetResult();
                await WaitAsync(() => FindLabel(page, "账号或后端已切换，请重新打开小区服务。"), "切换账号后没有清除原页面。");
                if (FindLabel(page, "咨询 · 隔离测试事项 · 办理中"))
                    throw new InvalidOperationException("切换账号后仍显示旧事项。");
                await SaveScreenAsync(Path.Combine(evidence, "04-account-changed.png"));
                await shell.GoToAsync("..");
                fixture.Unassigned = true;
                await shell.GoToAsync("CommunityService");
                await WaitAsync(() => FindLabel(shell.CurrentPage, "尚未确认您在试点小区的服务关系，请联系平台或本小区团长核实。"),
                    "无归属顾客没有看到核实途径。");
                await SaveScreenAsync(Path.Combine(evidence, "05-unassigned.png"));
                await File.WriteAllTextAsync(Path.Combine(evidence, "community-passed.txt"), "入口、团长、提交、进度、账号切换、迟到结果、无归属");
            }
            catch (Exception error) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), error.ToString()); }
        };
        return new Window(shell) { Title = "隔离验收 · 本小区服务" };
    }

    private sealed class CommunityProfileProbe(ShopContext shops, CustomerContext customers, SettingsService settings, ShopRegistrationService service)
        : ProfileView(new ViewModels.ProfileViewModel(null, null, settings, null, null, null, new ViewModels.ShopApplicationStatusViewModel(null, null, null)),
            shops, new ViewModels.ShopCustomerViewModel(customers, shops, null), null, null, customers, null, service)
    {
        protected override bool InitializeViewModelOnAppearing => false;
        protected override bool RefreshCurrencyOnAppearing => false;
    }

    private sealed class CommunityServiceRoute(ShopRegistrationService service, CustomerContext customers) : RouteFactory
    {
        public override Element GetOrCreate() => new CommunityServiceView(service, customers);
        public override Element GetOrCreate(IServiceProvider services) => GetOrCreate();
    }

    private sealed class CommunityServiceFixture : HttpMessageHandler
    {
        private readonly Guid district = Guid.NewGuid();
        private eShop.Community.CommunityServiceWork[] work = [];
        internal bool DelayNextRead { get; set; }
        internal bool Unassigned { get; set; }
        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ResumeRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Accept() => work = [work.Single() with { State = "办理中" }];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string endpoint = "/api/community-captains/customer-service";
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/community-captains/access", StringComparison.Ordinal))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { admin = false, captain = false }) };
            if (request.Method == HttpMethod.Get && path.EndsWith(endpoint, StringComparison.Ordinal))
            {
                var state = new eShop.Community.CommunityServiceSnapshot(Unassigned ? [] :
                    [new(district, "隔离小区", "隔离团长", new("团长办公室", "09:00—17:00", "隔离电话"), [], work)]);
                if (DelayNextRead)
                {
                    DelayNextRead = false;
                    ReadStarted.TrySetResult();
                    await ResumeRead.Task;
                }
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(state) };
            }
            if (request.Method == HttpMethod.Post && path.EndsWith($"{endpoint}/{district:D}", StringComparison.Ordinal))
            {
                var command = await request.Content!.ReadFromJsonAsync<eShop.Community.CommunityCommand>(cancellationToken);
                if (command is not { Action: "service-work", Kind: "咨询", Name: "隔离测试事项", Text: "隔离测试说明" })
                    return new(HttpStatusCode.BadRequest);
                work = [new(Guid.NewGuid(), command.Kind, command.Name, "待受理")];
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new eShop.Community.CommunityDistrict { Id = district }) };
            }
            return new(HttpStatusCode.NotFound);
        }
    }

    private static async Task RunInformationAsync(NavigationPage nav, Uri endpoint, string publisher, string[] args, string evidence)
    {
        var visitor = args[1];
        var key = args[2];
        var region = args[3];
        var grants = JsonSerializer.Deserialize<Dictionary<string, Guid>>(Convert.FromBase64String(args[4]))!;
        using var publisherHttp = new HttpClient(new FixtureTransport(endpoint, publisher, information: true)) { BaseAddress = endpoint };
        using var visitorHttp = new HttpClient(new FixtureTransport(endpoint, visitor, information: true)) { BaseAddress = endpoint };
        string[] names = ["仓库出租", "求租商铺", "招聘装卸工", "求职周末场务", "闲置书桌转让", "旧手机回收"];
        var run = Guid.NewGuid().ToString("N")[..6];
        for (var index = 0; index < names.Length; index++)
        {
            var code = $"I{index + 1:00}";
            var category = LocalListingCategory.All[index];
            var directory = Path.Combine(evidence, code);
            Directory.CreateDirectory(directory);
            var publisherPage = await OpenAsync(publisherHttp, publisher);
            var title = $"{code} {names[index]} · {region} 撤回样例 {run}";
            var listing = await CreateAsync(publisherPage, title, 2);
            await SaveScreenAsync(Path.Combine(directory, "01-published.png"), 400);
            var visitorPage = await OpenAsync(visitorHttp, visitor);
            await SearchAsync(visitorPage, listing.Id, true);
            await SaveScreenAsync(Path.Combine(directory, "02-public-list.png"), 370);
            Click(visitorPage, $"open-{listing.Id:D}");
            await WaitAsync(() => Text(visitorPage, "title") == title, code + " public detail missing");
            AssertNoCommerce(visitorPage);
            Click(visitorPage, "contact");
            await WaitAsync(() => Text(visitorPage, "status").Contains("联系人申请待确认"), code + " contact request missing");
            await SaveScreenAsync(Path.Combine(directory, "03-contact.png"), 370);
            using var replay = await visitorHttp.PostAsync($"api/local-listings/{listing.Id:D}/contact", null);
            var contact = (await replay.Content.ReadFromJsonAsync<ContactEntry>())!;
            if (contact.State != "Pending") throw new InvalidOperationException($"{code} did not create a pending request");
            await StatusAsync(visitorHttp, "withdraw", listing.Id, HttpStatusCode.NotFound);
            await StatusAsync(visitorHttp, "checkout", listing.Id, HttpStatusCode.NotFound);
            await StatusAsync(visitorHttp, "payment", listing.Id, HttpStatusCode.NotFound);

            await nav.PopAsync();
            Click(publisherPage, "back-list");
            await WaitAsync(() => Control<Button>(publisherPage, "mine") is not null, code + " publisher list missing");
            Click(publisherPage, "mine");
            await WaitAsync(() => Control<Button>(publisherPage, $"withdraw-{listing.Id:D}") is not null, code + " withdraw missing");
            Click(publisherPage, $"withdraw-{listing.Id:D}");
            await WaitAsync(() => Text(publisherPage, $"state-{listing.Id:D}").StartsWith("已撤回"), code + " withdrawal missing");
            await SaveScreenAsync(Path.Combine(directory, "04-withdrawn.png"), 370);
            await StatusAsync(visitorHttp, "contact", listing.Id, HttpStatusCode.NotFound);
            Click(publisherPage, "back-list");
            await WaitAsync(() => Control<Button>(publisherPage, "publish-form") is not null, code + " publication form missing");
            var expiryTitle = $"{code} {names[index]} · {region} 到期样例 {run}";
            var expiring = await CreateAsync(publisherPage, expiryTitle, 1);
            visitorPage = await OpenAsync(visitorHttp, visitor);
            await SearchAsync(visitorPage, expiring.Id, true);
            if (Control<Button>(visitorPage, $"open-{listing.Id:D}") is not null)
                throw new InvalidOperationException($"{code} withdrawn record is still public");
            var afterExpiry = $"fixture/information/clock?at={Uri.EscapeDataString(expiring.ExpiresAt.ToString("O"))}";
            using var clock = new HttpRequestMessage(HttpMethod.Post, afterExpiry);
            clock.Headers.Add("X-Information-Fixture", key);
            using var moved = await visitorHttp.SendAsync(clock);
            moved.EnsureSuccessStatusCode();

            Click(visitorPage, $"open-{expiring.Id:D}");
            await WaitAsync(() => Text(visitorPage, "status").Contains("停止公开"), code + " stale detail still exposed");
            await SaveScreenAsync(Path.Combine(directory, "05-expired-detail.png"), 370);
            Click(visitorPage, "back-list");
            await WaitAsync(() => Text(visitorPage, "status").Contains("暂无公开信息"), code + " expired listing still public");
            await SaveScreenAsync(Path.Combine(directory, "06-expired-list.png"), 370);
            await StatusAsync(visitorHttp, "contact", expiring.Id, HttpStatusCode.NotFound);
            using var hidden = await visitorHttp.GetAsync($"api/local-listings/{listing.Id:D}");
            if (hidden.StatusCode != HttpStatusCode.NotFound) throw new InvalidOperationException($"{code} withdrawn detail is still public");

            await nav.PopAsync();
            Click(publisherPage, "back-list");
            await WaitAsync(() => Control<Button>(publisherPage, "mine") is not null, code + " mine entry missing");
            Click(publisherPage, "mine");
            await WaitAsync(() => Text(publisherPage, $"state-{expiring.Id:D}").StartsWith("已到期"), code + " expired state missing");
            await SaveScreenAsync(Path.Combine(directory, "07-expired-mine.png"), 370);
            await nav.PopAsync();

            var receipt = new { code, listing = listing.Id, expiring = expiring.Id, contact = contact.Id,
                expiresAt = expiring.ExpiresAt, unauthorizedWithdraw = 404, checkout = 404, payment = 404,
                withdrawnContact = 404, expiredContact = 404, withdrawnDetail = 404 };
            await File.WriteAllTextAsync(Path.Combine(directory, "receipt.json"), JsonSerializer.Serialize(receipt));

            async Task<LocalListingsPage> OpenAsync(HttpClient http, string actor)
            {
                var identity = new IdentityMockService();
                await identity.SignInAsync();
                var customer = new CustomerContext();
                customer.TrySetIdentity(customer.Current.Scope, new UserInfo { UserId = actor, Roles = ["Registered"] });
                var page = new LocalListingsPage(new ShopRegistrationService(http, new SettingsService(), identity),
                    customer, customer.Current.Scope);
                await nav.PushAsync(page);
                await WaitAsync(() => Control<Entry>(page, "region") is not null, "Native information list did not load");
                Control<Entry>(page, "region").Text = region;
                Control<Picker>(page, "category").SelectedIndex = index;
                return page;
            }

            async Task<LocalListing> CreateAsync(LocalListingsPage page, string requestTitle, int days)
            {
                Click(page, "publish-form");
                await WaitAsync(() => Control<Entry>(page, "publish-region") is not null, code + " publish missing");
                Control<Entry>(page, "title").Text = requestTitle;
                Control<Entry>(page, "publish-region").Text = region;
                Control<Entry>(page, "location").Text = "测试片区";
                Control<Entry>(page, "schedule").Text = "周六上午";
                Control<Editor>(page, "description").Text = "隔离测试信息，参考价用于联系";
                Control<Entry>(page, "from").Text = "50";
                Control<Entry>(page, "to").Text = "60";
                Control<Picker>(page, "unit").SelectedIndex = 1;
                Control<Entry>(page, "days").Text = days.ToString();
                if (grants.TryGetValue(category.Key, out var authorization))
                {
                    if (category.Key == "recycling")
                        Elements(page).OfType<Picker>().Single(item => item.Title == "发布身份").SelectedIndex = 1;
                    Control<Entry>(page, "subject").Text = "隔离测试发布主体";
                    Control<Entry>(page, "authorization").Text = authorization.ToString("D");
                }
                Click(page, "publish");
                await WaitAsync(() => Text(page, "title") == requestTitle, code + " failed to publish: " + Text(page, "status"));
                using var reply = await publisherHttp.GetAsync("api/local-listings/mine");
                var mine = (await reply.Content.ReadFromJsonAsync<LocalListing[]>())!;
                return mine.Single(item => item.Title == requestTitle);
            }
        }
        await File.WriteAllTextAsync(Path.Combine(evidence, "done.txt"), "PASS");
    }

    private static async Task SearchAsync(LocalListingsPage page, Guid id, bool present)
    {
        Click(page, "search");
        await WaitAsync(() => present
            ? Control<Button>(page, $"open-{id:D}") is not null
            : Text(page, "status").Contains("暂无公开信息"), "Native public information list did not update");
    }

    private static async Task StatusAsync(HttpClient client, string action, Guid id, HttpStatusCode expected)
    {
        using var response = await client.PostAsync($"api/local-listings/{id:D}/{action}", null);
        if (response.StatusCode != expected)
            throw new InvalidOperationException($"{action}: expected {expected}, got {response.StatusCode}");
    }

    private static void AssertNoCommerce(LocalListingsPage page)
    {
        if (Elements(page).OfType<Button>().Any(button => button.Text is "下单" or "购买" or "加入购物车" or "付款"))
            throw new InvalidOperationException("Information detail exposed a commerce action");
    }

    private static T Control<T>(Page page, string id) where T : VisualElement =>
        Elements(page).OfType<T>().FirstOrDefault(item => item.AutomationId == $"listing-{id}");

    private static string Text(Page page, string id) => Control<Label>(page, id)?.Text ?? "";
    private static void Click(Page page, string id) => ((IButton)Control<Button>(page, id)).Clicked();
    private static Window CreatePickupRescheduleProbe(string evidence)
    {
        Directory.CreateDirectory(evidence);
        var settings = new SettingsService();
        var identity = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "pickup-reschedule-isolated");
        var customers = new CustomerContext(settings);
        customers.TrySetIdentity(customers.Current.Scope, identity.User);
        var fixture = new PickupRescheduleNativeFixture();
        var service = new ShopRegistrationService(new HttpClient(fixture), settings, identity);
        var feed = new TradeReminderPage(service, customers);
        var shell = new Shell { FlyoutBehavior = FlyoutBehavior.Disabled };
        shell.Items.Add(new ShellContent { Title = "交易提醒", Route = "TradeReminderProbe", Content = feed });
        var started = false;
        feed.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                foreach (var (code, prefix) in new[] { ("WK54-STORE", "ordinary"), ("WK54-FOOD", "restaurant") })
                {
                    await WaitAsync(() => FindButton(feed, "查看订单 " + code) is not null, $"未收到 {code} 自提改期提醒。");
                    ((IButton)FindButton(feed, "查看订单 " + code)!).Clicked();
                    await WaitAsync(() => shell.CurrentPage is TradeReminderOrderPage order
                        && FindButton(order, "确认新自提时段") is not null, "未显示待确认和新旧自提时段。");
                    var page = shell.CurrentPage;
                    bool Starts(string text) => Elements(page).OfType<Label>().Any(label => label.Text?.StartsWith(text, StringComparison.Ordinal) == true);
                    if (!Starts("当前安排 2026-12-07") || !Starts("原时段 2026-12-07") || !Starts("新时段 2026-12-08"))
                        throw new InvalidOperationException("确认前的当前安排或新旧时段有误。");
                    await SaveScreenAsync(Path.Combine(evidence, prefix + "-pending.png"), OperatingSystem.IsAndroid() ? 3900 : 700);
                    ((IButton)FindButton(page, "确认新自提时段")!).Clicked();
                    await WaitAsync(() => FindLabel(page, "已确认改期") && Starts("当前安排 2026-12-08")
                        && FindButton(page, "确认新自提时段") is null, "顾客确认后没有使用新安排。");
                    await SaveScreenAsync(Path.Combine(evidence, prefix + "-confirmed.png"), OperatingSystem.IsAndroid() ? 3900 : 700);
                    await page.Navigation.PopAsync();
                    await WaitAsync(() => shell.CurrentPage == feed, "没有回到交易提醒。");
                    ((IButton)FindButton(feed, "刷新")!).Clicked();
                    await WaitAsync(() => FindLabel(feed, "自提改期已确认，请按订单的新时段办理。"), "缺少确认后的交易提醒。");
                }
                if (fixture.Confirmed != 2) throw new InvalidOperationException("两笔样单必须各确认一次。");
                await SaveScreenAsync(Path.Combine(evidence, "reminders.png"), OperatingSystem.IsAndroid() ? 3900 : 700);
                customers.TrySetIdentity(customers.Current.Scope, new NativeWitnessIdentity(Guid.NewGuid().ToString(), "pickup-switch").User);
                await WaitAsync(() => FindButton(feed, "查看订单 WK54-STORE") is null && FindButton(feed, "查看订单 WK54-FOOD") is null,
                    "切换账号后显示了旧订单。");
                await File.WriteAllTextAsync(Path.Combine(evidence, "pickup-reschedule-passed.txt"),
                    "普通自提 WK54-STORE、餐饮自提 WK54-FOOD 独立样单。原时段 12-07，新时段 12-08。确认前原单未变，确认后更新安排并回查提醒。换号隔离通过。");
            }
            catch (Exception error) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), error.ToString()); }
        };
        return new Window(shell) { Title = "隔离验收 · 自提改期" };
    }

    private sealed class PickupRescheduleNativeFixture : HttpMessageHandler
    {
        private readonly (Guid Order, Guid Change, string Number, bool Food)[] _orders =
            [(Guid.NewGuid(), Guid.NewGuid(), "WK54-STORE", false), (Guid.NewGuid(), Guid.NewGuid(), "WK54-FOOD", true)];
        private readonly HashSet<Guid> _accepted = [];
        private static readonly DateTime Original = new(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime New = Original.AddDays(1);
        internal int Confirmed => _accepted.Count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/trade-reminders", StringComparison.Ordinal))
                return Json(new TradeReminderFeed(true, false, _orders.Select(row => new TradeReminder(
                    _accepted.Contains(row.Change) ? "pickup-reschedule-confirmed" : "pickup-reschedule-proposed", row.Change,
                    10, row.Order, row.Number, DateTime.UtcNow, New, New.AddHours(1))).ToArray()));
            foreach (var row in _orders)
            {
                var confirmed = _accepted.Contains(row.Change);
                var root = $"/api/hosted-shops/10/commerce/orders/{row.Order:D}";
                if (path.EndsWith(root + "/pickup-reschedule", StringComparison.Ordinal))
                {
                    var input = await request.Content!.ReadFromJsonAsync<PickupRescheduleDecision>(ct);
                    if (input?.ChangeKey != row.Change || input.Accepted != true || !_accepted.Add(row.Change))
                        return new(HttpStatusCode.Conflict);
                    return Json(Schedule(true));
                }
                if (path.EndsWith(root, StringComparison.Ordinal))
                    return Json(new StoreOrder(row.Order, row.Number, 30, "CNY", 2, 2, DateTime.UtcNow, "{}")
                    { IsOccasion = row.Food, PickupStatus = row.Food ? null : "ready", PickupSchedule = Schedule(confirmed) });

                PickupSchedule Schedule(bool accepted) => new(row.Number, row.Food, accepted ? New : Original,
                    (accepted ? New : Original).AddHours(1), "Asia/Shanghai", false, !accepted,
                    [new(row.Change, Original, Original.AddHours(1), New, New.AddHours(1), accepted ? true : null)]);
            }
            return new(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }

    private static Window CreateRetentionJourneyProbe(string evidence)
    {
        Directory.CreateDirectory(evidence);
        var settings = new SettingsService();
        var identity = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "retention-isolated");
        var customers = new CustomerContext(settings);
        customers.TrySetIdentity(customers.Current.Scope, identity.User);
        var shops = new ShopContext(null, customers);
        var fixture = new RetentionJourneyFixture();
        var service = new ShopRegistrationService(new HttpClient(fixture), settings, identity);
        var profile = new CommunityProfileProbe(shops, customers, settings, service);
        var dialogs = new RetentionCheckoutDialog();
        var shell = new Shell { FlyoutBehavior = FlyoutBehavior.Disabled };
        shell.Items.Add(new ShellContent { Title = "我的", Route = "Profile", Content = profile });
        Routing.RegisterRoute("CommunityService", new CommunityServiceRoute(service, customers));
        Routing.RegisterRoute("TradeReminders", new TradeReminderProbeRoute(service, customers));
        Routing.RegisterRoute("RepeatPurchase", new RepeatPurchaseProbeRoute(service, customers, shops));
        Routing.RegisterRoute("StoreCheckout", new RepeatCheckoutProbeRoute(service, identity, customers, dialogs));
        var started = false;
        profile.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                Click(Elements(profile).OfType<Button>().Single(button => button.AutomationId == "ProfileNav_community"));
                await WaitAsync(() => FindButton(profile, "打开本小区服务") is not null, "没有本小区服务入口。");
                Click(FindButton(profile, "打开本小区服务"));
                await WaitAsync(() => shell.CurrentPage is CommunityServiceView page && FindButton(page, "提交给本小区团长") is not null, "没有小区服务表单。");
                var community = shell.CurrentPage;
                Elements(community).OfType<Entry>().Single().Text = "隔离测试事项";
                Elements(community).OfType<Editor>().Single().Text = "隔离测试说明";
                Click(FindButton(community, "提交给本小区团长"));
                await WaitAsync(() => FindLabel(community, "咨询 · 隔离测试事项 · 待受理"), "事项未进入待受理。");
                fixture.Community.Accept();
                Click(FindButton(community, "刷新"));
                await WaitAsync(() => FindLabel(community, "咨询 · 隔离测试事项 · 办理中"), "团长受理未对顾客显示。");
                await SaveScreenAsync(Path.Combine(evidence, "01-community.png"), 1000);

                await shell.GoToAsync("..");
                Click(Elements(profile).OfType<Button>().Single(button => button.AutomationId == "ProfileNav_trade-reminders"));
                await WaitAsync(() => FindButton(profile, "打开交易提醒") is not null, "没有交易提醒入口。");
                Click(FindButton(profile, "打开交易提醒"));
                await WaitAsync(() => shell.CurrentPage is TradeReminderPage page && FindLabel(page, "可自提")
                    && FindButton(page, "查看订单 " + fixture.FirstNumber) is not null, "首单没有可自提提醒。");
                var reminders = shell.CurrentPage;
                await SaveScreenAsync(Path.Combine(evidence, "02-reminders.png"), 1000);
                Click(FindButton(reminders, "查看订单 " + fixture.FirstNumber));
                await WaitAsync(() => shell.CurrentPage is TradeReminderOrderPage page && FindLabel(page, fixture.FirstNumber), "提醒打开了错误的订单。");
                if (FindButton(shell.CurrentPage, "按上次清单选购") is not null)
                    throw new InvalidOperationException("仍待自提的首单不应开放复购。");

                fixture.CompletePickup();
                await shell.CurrentPage.Navigation.PopAsync();
                await WaitAsync(() => shell.CurrentPage == reminders && FindButton(reminders, "查看订单 " + fixture.FirstNumber) is not null, "无法返回交易提醒。");
                Click(FindButton(reminders, "查看订单 " + fixture.FirstNumber));
                await WaitAsync(() => shell.CurrentPage is TradeReminderOrderPage page
                    && FindButton(page, "按上次清单选购") is not null, "已履约首单无法打开复购。");
                Click(FindButton(shell.CurrentPage, "按上次清单选购"));
                await WaitAsync(() => shell.CurrentPage is RepeatPurchasePage page && FindLabel(page, "下架商品 × 1")
                    && FindButton(page, "确认将可购项加入本店购物车") is { IsEnabled: true }, "清单未显示可购及失效项目。");
                await SaveScreenAsync(Path.Combine(evidence, "03-review.png"), 1000);
                Click(FindButton(shell.CurrentPage, "确认将可购项加入本店购物车"));
                await WaitAsync(() => shell.CurrentPage is StoreCheckoutView page
                    && page.BindingContext is ViewModels.StoreCheckoutViewModel checkout
                    && checkout.CurrentShop?.Id == 10 && checkout.Cart?.Items.Count == 1, "未进入同店普通购物车。");
                if (fixture.Created is not null) throw new InvalidOperationException("确认清单时创建了订单。");
                var cart = (ViewModels.StoreCheckoutViewModel)shell.CurrentPage.BindingContext;
                cart.Recipient = "隔离顾客";
                cart.Phone = "1234567";
                cart.Address = "隔离地址";
                await cart.SubmitCommand.ExecuteAsync(null);
                if (fixture.Created is not null || dialogs.Reviews != 1) throw new InvalidOperationException("返回修改时提交了订单。");
                dialogs.Approved = true;
                await cart.SubmitCommand.ExecuteAsync(null);
                await WaitAsync(() => cart.Orders.Any(order => order.RequestId == fixture.Created?.RequestId)
                    && cart.Receipt.Contains("待付款", StringComparison.Ordinal), "普通结算没有显示第二单待付款。");
                await SaveScreenAsync(Path.Combine(evidence, "04-repurchase-order.png"), OperatingSystem.IsAndroid() ? 6000 : 1000);

                await shell.GoToAsync("..");
                await WaitAsync(() => shell.CurrentPage is RepeatPurchasePage page && FindLabel(page, "下架商品 × 1"), "无法返回已复核清单。");
                var previous = shell.CurrentPage;
                var other = new NativeWitnessIdentity(Guid.NewGuid().ToString(), "retention-isolated-other");
                customers.TrySetIdentity(customers.Current.Scope, other.User);
                await WaitAsync(() => FindLabel(previous, "账号或店铺已切换，请从当前订单重新打开清单。")
                    && !FindLabel(previous, "下架商品 × 1"), "换号后仍显示旧清单。");
                await SaveScreenAsync(Path.Combine(evidence, "05-account-switch.png"), 1000);
                await File.WriteAllTextAsync(Path.Combine(evidence, "journey-passed.txt"),
                    $"事项待受理到办理中。首单 {fixture.FirstNumber} 可自提，核销后可复购。次单 {fixture.Created?.OrderNumber} 待付款。商品失效和切换账号已核对。");
            }
            catch (Exception error) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), error.ToString()); }
        };
        return new Window(shell) { Title = "隔离验收 · 首轮串联走单" };

        static void Click(Button? button) => ((IButton)(button ?? throw new InvalidOperationException("没有操作按钮。"))).Clicked();
    }

    private sealed class RetentionCheckoutDialog : eShop.ClientApp.Services.IDialogService
    {
        internal bool Approved { get; set; }
        internal int Reviews { get; private set; }
        public Task ShowAlertAsync(string message, string title, string buttonLabel) => Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message, string title, string accept, string cancel)
        {
            if (title != "确认下单" || !message.Contains("隔离试点店", StringComparison.Ordinal))
                throw new InvalidOperationException("普通结算未显示本店确认信息。");
            Reviews++;
            return Task.FromResult(Approved);
        }
    }

    private sealed class RetentionJourneyFixture : HttpMessageHandler
    {
        private readonly Guid _first = Guid.NewGuid();
        private readonly DateTime _started = DateTime.UtcNow;
        private readonly HttpMessageInvoker _community;
        private bool _completed;
        private bool _merged;
        internal CommunityServiceFixture Community { get; } = new();
        internal StoreOrder? Created { get; private set; }
        internal string FirstNumber { get; } = OperatingSystem.IsAndroid() ? "WK53-A-FIRST" : "WK53-W-FIRST";
        private static readonly ShopDirectoryEntry Shop = new(10, "隔离试点店", "日用品", "试点街", false);
        private const string Quote = "isolated-current-quote";
        private const string Confirmation = "isolated-repeat-confirmation";

        internal RetentionJourneyFixture() => _community = new(Community);

        internal void CompletePickup() => _completed = true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/api/community-captains/", StringComparison.Ordinal))
                return await _community.SendAsync(request, ct);
            if (path.EndsWith("/api/shops/directory")) return Json(new[] { Shop });
            if (path.EndsWith("/api/public/mall/shops/10/bundles")) return Json(Array.Empty<StoreBundleOption>());
            if (path.EndsWith("/api/trade-reminders"))
                return Json(new TradeReminderFeed(true, false, [new("pickup-ready", _first, Shop.Id, _first, FirstNumber, _started, null, null)]));
            var root = $"/api/hosted-shops/{Shop.Id}/commerce";
            var order = new StoreOrder(_first, FirstNumber, 25, "CNY", _completed ? 6 : 2, 2, _started, "{}")
            {
                CanRepeatPurchase = _completed,
                PickupStatus = _completed ? "completed" : "ready",
                Items = [new(9, "试点纸巾", 20, 1, 20), new(12, "下架商品", 5, 1, 5)]
            };
            if (path.EndsWith(root + "/orders/" + _first.ToString("D"), StringComparison.Ordinal)) return Json(order);
            if (path.EndsWith(root + "/orders", StringComparison.Ordinal)) return Json(Created is { } second ? new[] { second, order } : [order]);
            if (path.EndsWith(root + "/cart", StringComparison.Ordinal))
                return Json(new StoreCart(_merged ? 1 : 0, "CNY",
                    _merged && Created is null ? [new(9, Guid.Empty, "试点纸巾", 24, 1, 6, true, false, true)] : []) { Quote = Quote });
            if (path.EndsWith(root + "/orders/" + _first.ToString("D") + "/repeat-purchase", StringComparison.Ordinal) && _completed)
            {
                if (request.Method == HttpMethod.Get)
                    return Json(new RepeatPurchasePreview(_first, FirstNumber, Shop.Id, Shop.Name, "CNY", "CNY", "营业中",
                        "营业时段 09:00–17:00", "配送", Confirmation,
                        [new(9, "试点纸巾", 1, 20, 24, 6, "常规规格", "常规规格", null, null, null),
                         new(12, "下架商品", 1, 5, null, null, "常规规格", "", null, null, "商品已下架。")]));
                var input = await request.Content!.ReadFromJsonAsync<RepeatPurchaseConfirmation>(ct);
                if (_merged || input?.Confirmation != Confirmation) return new(HttpStatusCode.Conflict);
                _merged = true;
                return Json(true);
            }
            if (path.EndsWith(root + "/checkout", StringComparison.Ordinal) && _merged && Created is null)
            {
                var input = await request.Content!.ReadFromJsonAsync<StoreCheckoutRequest>(ct);
                if (input is null || input.Revision != 1 || input.ExpectedQuote != Quote || input.ExpectedTotal != 24 || input.Pickup)
                    return new(HttpStatusCode.Conflict);
                Created = new(input.RequestId, FirstNumber.Replace("FIRST", "SECOND"), 24, "CNY", 1, 0, DateTime.UtcNow, "{}");
                return Json(Created);
            }
            return new(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }

}
#endif
