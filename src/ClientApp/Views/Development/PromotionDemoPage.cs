#if DEBUG && WINDOWS
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Catalog;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Views.Templates;
using Microsoft.Extensions.DependencyInjection;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views.Development;

// Opt-in, process-local promotion configuration and visual demo. Never delegates writes to real services.
public sealed class PromotionDemoPage : ContentPage
{
    private readonly DemoStore _store = new();
    private readonly CustomerContext _customers = new();
    private readonly ShopContext _shops;
    private readonly Label _scope = new() { FontSize = 12, TextColor = Color.FromArgb("#155E63") };
    private readonly Label _shopName = new() { FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
    private readonly Button _closeShop = new() { Text = "退店", HorizontalOptions = LayoutOptions.End, BackgroundColor = Colors.Transparent, TextColor = Colors.Black };
    private readonly VerticalStackLayout _details = new() { Spacing = 8 };
    private readonly Grid _cards = new() { ColumnSpacing = 10 };
    private readonly Label _status = new() { FontSize = 12, TextColor = Color.FromArgb("#155E63") };
    private CatalogItem _selected;
    internal static AppShell CreateShell()
    {
        var catalog = new PromotionDemoPage();
        var shell = new AppShell(new DemoNavigation(catalog));
        var main = shell.Items.Single(item => item.Route == "Main");
        foreach (var section in main.Items.Where(section => section.Items.Any(content => content.Route is "ShopOperations" or "PlatformMaintenance")).ToArray())
            main.Items.Remove(section);
        foreach (var section in main.Items)
        foreach (var content in section.Items)
        {
            content.ContentTemplate = null;
            content.Content = content.Route == "Catalog" ? catalog : content.Route == "Profile" ? new DemoProfile(catalog) : new ContentPage {
                Title = content.Title, Content = new Label { Text = content.Route == "Map"
                    ? "模拟平台地图 · 切换到 CATALOG 查看商品。" : "模拟客户页面 · 不读取真实账号。", Margin = 24 } };
        }
        main.CurrentItem = main.Items.Single(section => section.Items.Any(content => content.Route == "Catalog"));
        shell.CurrentItem = main;
        shell.FlyoutBehavior = FlyoutBehavior.Disabled;
        foreach (var item in shell.Items.Where(item => item.Route != "Main")) item.IsVisible = false;
        return shell;
    }
    public PromotionDemoPage()
    {
        _customers.TrySetIdentity(_customers.Current.Scope, new() { UserId = "promotion-demo-customer", PreferredUsername = "模拟客户", Name = "模拟客户", Roles = ["Registered"] });
        _customers.TrySetUnreadCount(_customers.Current.Scope,3);
        _shops = new ShopContext(_store, _customers);
        _shops.ShopChanged += (_, _) => RefreshScope();
        _closeShop.Clicked += (_, _) => { _shops.ClearShop(); Refresh(); };
        Title = "全优惠模拟演示"; BackgroundColor = Color.FromArgb("#F5F6F7");
        var header = CreateDemoHeader(_shopName,_closeShop);
        SizeChanged += (_, _) => header.WidthRequest = Math.Max(0, Width - 32);
        Shell.SetTitleView(this, header);
        var editor = new Button { Text = "打开后台活动配置（模拟）", HorizontalOptions = LayoutOptions.Start };
        editor.Clicked += async (_, _) =>
        {
            var vm = new ShopPromotionsViewModel(_store, new DemoNavigation(this));
            vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = PromotionDemoData.ShopId });
            var page = new DemoEditor(vm) { Title = "后台活动配置 · 模拟数据" };
            var notice = new Label { Text = "模拟后台：保存仅影响本演示进程；关闭后丢弃，不修改真实店铺。", TextColor = Colors.DarkRed, Margin = 16 };
            if (page.Content is ScrollView { Content: VerticalStackLayout body }) body.Children.Insert(0, notice);
            await Navigation.PushAsync(page);
        };
        var open = new Button { Text = "打开所选商品三栏详情", HorizontalOptions = LayoutOptions.Start };
        open.Clicked += async (_, _) => await OpenDetailAsync(false);
        var shopDetail = new Button { Text = "进入模拟店铺商品详情", HorizontalOptions = LayoutOptions.Start };
        shopDetail.Clicked += async (_, _) => await OpenDetailAsync(true);
        for (var i = 0; i < 4; i++) _cards.ColumnDefinitions.Add(new(new GridLength(1, GridUnitType.Star)));
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 18, Spacing = 10, Children = {
            new Label { Text = "券 · 组 · 满减 · 限折 · 直降 · 免单 · 预告 · 尝 · 奖", FontSize = 22, FontAttributes = FontAttributes.Bold },
            new Label { Text = "模拟数据 · 四件商品覆盖全部优惠；限折、直降、免单分别展示，预告尚未生效。星级4.6分为模拟评价。", FontSize = 12 },
            _scope, editor, _cards, _status, new HorizontalStackLayout { Spacing = 8, Children = { open, shopDetail } }, _details
        } } };
        _store.Saved += Refresh;
        Refresh();
    }
    protected override void OnAppearing() { base.OnAppearing(); Refresh(); }
    protected override bool OnBackButtonPressed()
    {
        if (_shops.CurrentShopId is null) return base.OnBackButtonPressed();
        _shops.ClearShop(); Refresh(); return true;
    }
    private void RefreshScope()
    {
        var shop = _shops.CurrentShop;
        _shopName.Text = shop?.Name ?? "街商汇 · 平台";
        _closeShop.Text = shop is null ? "退出登录（模拟）" : "退店";
        _closeShop.IsEnabled = shop is not null;
        _scope.Text = shop is null ? "平台页面 · 当前客户店铺：无" : $"店铺页面 · 当前客户店铺：{shop.Name}（{shop.Id}）";
    }
    private Grid CreateDemoHeader(Label title,Button exit)
    {
        var name=new Label { FontSize=14,VerticalOptions=LayoutOptions.Center,MaximumWidthRequest=120,LineBreakMode=LineBreakMode.TailTruncation };
        var messages=new ImageButton { BackgroundColor=Colors.Transparent,Padding=8,HeightRequest=40,WidthRequest=40,Aspect=Aspect.AspectFit };
        messages.SetDynamicResource(ImageButton.SourceProperty,"PrivateMessageIconForTitleImageSource");
        SemanticProperties.SetDescription(messages,"当前账号私信");ToolTipProperties.SetText(messages,"私信");
        var badge=new BadgeView { Content=messages,BadgeColor=Color.FromArgb("#155E63"),TextColor=Colors.White,VerticalOptions=LayoutOptions.Center };
        void Update() { name.Text=_customers.Current.Name; badge.Text=_customers.Current.UnreadCount.ToString(); badge.IsBadgeVisible=_customers.Current.UnreadCount>0; }
        _customers.Changed+=Update; Update();
        messages.Clicked+=async(_,_)=>await DisplayAlertAsync("私信 · 模拟客户","当前演示有3封模拟未读私信。正式应用打开当前登录账号的私信收件箱；演示不读取或发送真实消息。","关闭");
        var header=new Grid { ColumnDefinitions={new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto)},ColumnSpacing=10 };
        header.Add(new Image { Source="logo_header.png",WidthRequest=36,HeightRequest=36 },0);
        header.Add(title,1);header.Add(name,2);header.Add(badge,3);header.Add(exit,4);
        return header;
    }
    private async Task OpenDetailAsync(bool inShop)
    {
        if (inShop) await _shops.SetShopAsync(PromotionDemoData.ShopId);
        var vm = new CatalogItemViewModel(Handler.MauiContext.Services.GetRequiredService<IAppEnvironmentService>(), new DemoNavigation(this),_customers);
        var selection = new CatalogDetailSelection();
        if (inShop && _selected.Variants?.Values?.FirstOrDefault() is { } standard) selection.ValueIds = [standard.Id];
        vm.ApplyQueryAttributes(new Dictionary<string, object> {
            ["CatalogItem"] = _selected, ["IsPreview"] = !inShop, ["DetailSelection"] = selection,
            ["DismissAction"] = (Func<Task>)(async () => await Navigation.PopAsync()),
            ["CanExitShop"] = (Func<bool>)(() => inShop && _shops.CurrentShopId == PromotionDemoData.ShopId),
            ["ExitShopAction"] = (Func<Task>)(async () => { await Navigation.PopAsync(); _shops.ClearShop(); Refresh(); }),
            ["AddAction"] = (Func<Task>)(() => { vm.Message = "模拟店内详情：没有写入真实购物车。"; return Task.CompletedTask; }),
            ["ShopHeader"] = new CatalogDetailHeader(PromotionDemoData.ShopId, "全优惠模拟店", ImageSource.FromFile("logo_header.png"), Color.FromArgb("#155E63")) });
        await Navigation.PushAsync(new DemoDetail(vm, inShop));
    }
    private void Refresh()
    {
        RefreshScope();
        var id = _selected?.Id ?? 1;
        _cards.Children.Clear();
        foreach (var product in _store.Products)
        {
            var item = PromotionDemoData.Card(product);
            var card = new ProductTemplate { BindingContext = item,
                OpenDetailsCommand = new Command<CatalogItem>(Select),
                AddToCartCommand = new Command<CatalogItem>(_ => _status.Text = "模拟演示：没有写入购物车。") };
            var choose = new Button { Text = product.Id == 4 ? "查看预告规则" : "查看优惠规则", FontSize = 12 };
            choose.Clicked += (_, _) => Select(item);
            _cards.Add(new VerticalStackLayout { Spacing = 4, Children = { card, choose } }, product.Id - 1, 0);
        }
        Select(PromotionDemoData.Card(_store.Products.Single(row => row.Id == id)));
    }
    private void Select(CatalogItem item)
    {
        _selected = item; _details.Children.Clear();
        _status.Text = $"当前：{item.Name} · 单件活动价 {item.DisplayPrice:0.##} 元 · 组合示例：手表1件＋头盔1件，整组160元";
        foreach (var detail in item.GetPromotionDetails(amount => $"¥{amount:0.##}"))
        {
            var description = detail.Title.StartsWith("组") ? "模拟组合：运动手表1件＋骑行头盔1件，整组160元；单品活动不重复叠加到组合总价。" : detail.Description;
            _details.Children.Add(new Border { Padding = 10, BackgroundColor = Colors.White, Stroke = Color.FromArgb("#E5E7EB"), Content =
                new VerticalStackLayout { Spacing = 4, Children = {
                    new Label { Text = detail.Title, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#B52536") },
                    new Label { Text = description, FontSize = 13, LineBreakMode = LineBreakMode.WordWrap }
                } } });
        }
    }
    private sealed class DemoDetail : CatalogItemView
    {
        public DemoDetail(CatalogItemViewModel vm, bool inShop = false) : base(vm)
        {
            NavigationPage.SetHasNavigationBar(this, false);
            if (inShop)
            {
                // Match the normal ShopCatalogItemView layout without connecting the demo to a real shop.
                Shell.SetPresentationMode(this, PresentationMode.NotAnimated);
                Shell.SetBackButtonBehavior(this, new BackButtonBehavior { IsVisible = false, IsEnabled = false });
                Padding = 0;
                BackgroundColor = Colors.White;
            }
            if (FindByName("PreviewFooter") is Border footer)
                footer.Content = new Label { Text = "模拟预览 · 选型可查看价格变化；不切换真实店铺、不写入购物车。", FontSize = 12, TextColor = Color.FromArgb("#53706A") };
        }
        protected override bool RefreshCurrencyOnAppearing => false;
    }
    private sealed class DemoEditor(ShopPromotionsViewModel vm) : ShopPromotionsView(vm)
    { protected override bool RefreshCurrencyOnAppearing => false; }
    private sealed class DemoProfile : ContentPage
    {
        private readonly PromotionDemoPage _root;
        private readonly ShopCustomerViewModel _vm;
        private readonly ShopCustomerView _shopView;
        private readonly Label _platform = new() { Text = "我的 · 模拟客户\n请选择店铺，查看角色、订单和券包。", Margin = 24, FontSize = 18 };
        private readonly Label _title = new() { FontSize = 18, VerticalOptions = LayoutOptions.Center };
        private readonly Button _exit = new() { Text = "退店", BackgroundColor = Colors.Transparent, TextColor = Colors.Black };
        public DemoProfile(PromotionDemoPage root)
        {
            _root = root; Title = "我的";
            _vm = new(root._customers, root._shops, new DemoCommerce());
            _shopView = new(_vm);
            Content = new Grid { Children = { _platform, _shopView } };
            var header = root.CreateDemoHeader(_title,_exit);
            Shell.SetTitleView(this, header);
            SizeChanged += (_, _) => header.WidthRequest = Math.Max(0, Width - 32);
            _exit.Clicked += async (_, _) => { root._shops.ClearShop(); await Shell.Current.GoToAsync("//Main/Catalog"); };
            root._shops.ShopChanged += (_, _) => Update();
        }
        private void Update()
        {
            var inShop = _root._shops.CurrentShopId is not null;
            _title.Text = inShop ? _root._shops.CurrentShop.Name : "我的";
            _exit.IsVisible = inShop; _shopView.IsVisible = inShop; _platform.IsVisible = !inShop;
        }
        protected override async void OnAppearing() { base.OnAppearing(); Update(); await _vm.ActivateAsync(); }
        protected override void OnDisappearing() { _vm.Deactivate(); base.OnDisappearing(); }
    }
    private sealed class DemoCommerce : IStoreCommerceService
    {
        public Task<List<StoreOrder>> GetStoreOrdersAsync(int shopId, CancellationToken ct) => Task.FromResult(new List<StoreOrder> {
            new(Guid.Parse("eb31fc71-4637-4fe9-942b-9627750c6eb0"), "DEMO-" + shopId + "-001", 80, "CNY", 0, 0, DateTime.UtcNow, "{}") {
                CouponCode="DEMO10",CouponDiscount=10,Items=[
                    new(1,"全优惠示例手表",30,2,60) { PictureUrl="fake_product_01.png",Attributes=[new(Guid.Empty,"型号","标准款")] },
                    new(2,"出行组合",30,1,30) { PictureUrl="fake_product_02.png",Components=[new(3,"头盔",1),new(4,"护具",2)] }]
            } });
        public Task<StoreCouponGrant[]> GetClaimedCouponsAsync(int shopId, CancellationToken ct) => Task.FromResult(new StoreCouponGrant[] { new("DEMO10", DateTime.UtcNow.AddDays(3)) {
            Status="available",History=[new("DEMO-"+shopId+"-H01",10,DateTime.UtcNow.AddDays(-1),DateTime.UtcNow.AddHours(-2))] } });
        public Task<StoreTaskCoupon[]> GetTaskWalletAsync(int shopId, CancellationToken ct) => Task.FromResult(new StoreTaskCoupon[] { new("TASK-DEMO5", "签到示例", "店铺任务券", DateTime.UtcNow.AddDays(5), "available") });
        public Task<List<ShopDirectoryEntry>> GetCheckoutStoresAsync(CancellationToken ct) => throw new NotSupportedException();
        private readonly Dictionary<int,StoreCart> _carts = [];
        public Task<StoreCart> GetStoreCartAsync(int shopId, CancellationToken ct)
        {
            if (!_carts.TryGetValue(shopId,out var cart)) _carts[shopId] = cart = new(1,"CNY",[
                new(1,Guid.Empty,"模拟手表",30,2,100,true,false,true) { PictureUrl="fake_product_01.png" },
                new(0,Guid.Empty,"模拟出行组合",30,1,100,true,false,true) { PictureUrl="fake_product_02.png",BundleId=1,Components=[new(3,"头盔",1),new(4,"护具",2)] }]);
            return Task.FromResult(cart);
        }
        public async Task<StoreCart> ChangeStoreCartAsync(int shopId, StoreCartChange change, CancellationToken ct)
        {
            var cart=await GetStoreCartAsync(shopId,ct);
            if(cart.Revision!=change.ExpectedRevision)throw new InvalidOperationException("模拟购物车已变化，请刷新。");
            var lines=cart.Items.Where(line=>change.Quantity>0||line.ProductId!=change.ProductId||line.BundleId!=change.BundleId)
                .Select(line=>line.ProductId==change.ProductId&&line.BundleId==change.BundleId?line with { Quantity=change.Quantity }:line).ToList();
            return _carts[shopId]=cart with {Revision=cart.Revision+1,Items=lines};
        }
        public Task<StoreBundleOption[]> GetStoreBundleOptionsAsync(int shopId, CancellationToken ct) => throw new NotSupportedException();
        public Task<StoreCart> ChangeStoreCouponAsync(int shopId, StoreCouponChange change, CancellationToken ct) => throw new NotSupportedException();
        public Task<StoreOrder> SubmitStoreOrderAsync(int shopId, StoreCheckoutRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<StoreOrder> ResumeStorePaymentAsync(int shopId, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<StoreOrder> CancelStoreOrderAsync(int shopId, Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class DemoNavigation(Page page) : INavigationService
    {
        public Task InitializeAsync() => Task.CompletedTask;
        public void SetAuthenticationState(bool authenticated) { }
        public async Task PopAsync() => await page.Navigation.PopAsync();
        public async Task NavigateToAsync(string route, IDictionary<string, object> parameters = null)
        {
            if(route=="Notifications")
            {
                await page.DisplayAlertAsync("私信 · 模拟客户","3封模拟未读私信。此演示不读取或发送真实消息。","关闭");
                return;
            }
            // These shortcuts are real in the normal application. The isolated demo never opens live management.
            await page.DisplayAlertAsync("模拟配置", route == "ShopCoupons"
                ? "券示例：DEMO10，启用，减10元；商品允许用券。实际券码与适用条件由正式优惠券管理配置。"
                : "组示例：手表1件＋头盔1件，整组160元。正式组合管理配置成员数量、库存和总价。", "返回");
        }
    }
    private sealed class DemoStore : IShopWorkspaceService
    {
        internal readonly ShopProduct[] Products = PromotionDemoData.Create(DateTimeOffset.Now);
        internal event Action Saved;
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned, CancellationToken ct) =>
            Task.FromResult(new List<ShopDirectoryEntry> { new(PromotionDemoData.ShopId, "全优惠模拟店", "", "", true, Role: "Customer") });
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId, bool management, int page, string search, CancellationToken ct) =>
            GetStoreProductsAsync(shopId, management, page, search, ct, null, null, null, null, null);
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId, bool management, int page, string search, CancellationToken ct, bool? published, string category, string brand, string tag, int? productId)
        {
            ct.ThrowIfCancellationRequested();
            var rows = Products.Where(row => (!productId.HasValue || row.Id == productId) && (string.IsNullOrEmpty(search) || row.Name.Contains(search))).ToList();
            return Task.FromResult(new ShopProductPage(0, 20, rows.Count, rows));
        }
        public Task<ShopProduct> SaveStoreProductAsync(int shopId, ShopProduct product, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var index = Array.FindIndex(Products, row => row.Id == product.Id);
            if (shopId != PromotionDemoData.ShopId || index < 0) throw new InvalidOperationException("仅允许保存模拟商品。");
            Products[index] = product; Saved?.Invoke(); return Task.FromResult(product);
        }
        public Task DeleteStoreProductAsync(int shopId, int productId, CancellationToken ct) => throw new NotSupportedException();
    }
}
#endif
