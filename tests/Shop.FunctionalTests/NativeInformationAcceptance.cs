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

namespace eShop.ClientApp.Views.Development;

internal static partial class NativeListingAcceptance
{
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
}
#endif
