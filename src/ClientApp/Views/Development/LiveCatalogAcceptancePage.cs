#if DEBUG && WINDOWS
using System.Text.Json;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Catalog;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views.Templates;
using eShop.StoreCommerce;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views.Development;

// An explicit local-only acceptance entry. All products, bundles and cart operations use real services.
public sealed class LiveCatalogAcceptancePage : ContentPage
{
    private readonly Label _status = new() { Text = "正在读取本机登录会话…", FontSize = 14 };
    private readonly Label _cart = new() { FontSize = 13 };
    private readonly Entry _user = new() { Placeholder = "本机测试账号", WidthRequest = 220 };
    private readonly Entry _password = new() { Placeholder = "密码", IsPassword = true, WidthRequest = 220 };
    private readonly HorizontalStackLayout _login = new() { Spacing = 8, IsVisible = false };
    private readonly Grid _cards = new() { ColumnSpacing = 12, RowSpacing = 12 };
    private IIdentityService _identity;
    private IStoreCommerceService _commerce;
    private IShopWorkspaceService _directory;
    private CustomerContext _customers;
    private bool _started, _busy;
    private int _singleClicks, _bundleClicks;
    private readonly int _shop = ReadShop();
    private readonly string _evidence = Environment.GetEnvironmentVariable("ESHOP_CATALOG_LIVE_EVIDENCE") ?? Path.Combine(FileSystem.CacheDirectory, "live-card-acceptance");
    private static int ReadShop() => int.TryParse(Environment.GetEnvironmentVariable("ESHOP_CATALOG_LIVE_SHOP"), out var shop) && shop > 0 ? shop : 2;

    public LiveCatalogAcceptancePage()
    {
        Title = "真实商品卡片验收";
        var signIn = new Button { Text = "登录本机后端" };
        signIn.Clicked += async (_, _) =>
        {
            if (_busy) return;
            _busy = true; signIn.IsEnabled = false;
            try
            {
                if (!await _identity.SignInAsync(_user.Text ?? "", _password.Text ?? ""))
                    throw new InvalidOperationException("登录失败，请检查本机测试账号。");
                await LoadAsync();
            }
            catch (Exception error) { _status.Text = error.Message; }
            finally { _password.Text = ""; _busy = false; signIn.IsEnabled = true; }
        };
        _login.Children.Add(_user); _login.Children.Add(_password); _login.Children.Add(signIn);
        for (var i = 0; i < 3; i++) _cards.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(330)));
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 18, Spacing = 12, Children =
        {
            new Label { Text = "真实商品卡片 · 本机后端", FontSize = 23, FontAttributes = FontAttributes.Bold },
            new Label { Text = "非模拟数据：复用正式 ProductTemplate、ShopRegistrationService 和 CatalogQuickAddService；仅对当前登录账号的验收店购物车操作。", FontSize = 12 },
            _login, _status, _cart, _cards
        } } };
        Loaded += async (_, _) =>
        {
            if (_started) return;
            _started = true;
            try
            {
                var services = Handler.MauiContext.Services;
                var settings = services.GetRequiredService<ISettingsService>();
                var localGateway = Environment.GetEnvironmentVariable("ESHOP_CATALOG_LIVE_GATEWAY");
                if (!string.IsNullOrWhiteSpace(localGateway) &&
                    !string.Equals(localGateway.TrimEnd('/'), settings.GatewayCatalogEndpointBase.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("验收地址与应用配置不同，请通过 EshopBackendConfigFile 或 EshopApiBase 重新构建验收包。");
                _identity = services.GetRequiredService<IIdentityService>();
                _commerce = services.GetRequiredService<IStoreCommerceService>();
                _directory = services.GetRequiredService<IShopWorkspaceService>();
                _customers = services.GetRequiredService<CustomerContext>();
                Directory.CreateDirectory(_evidence);
                await LoadAsync();
            }
            catch (Exception error) { _status.Text = error.Message; _login.IsVisible = true; }
        };
    }

    private async Task LoadAsync()
    {
        var user = await _identity.GetUserInfoAsync();
        if (user.IsGuestIdentity || string.IsNullOrWhiteSpace(user.UserId))
        {
            _status.Text = "请在此窗口登录本机注册测试账号，登录后加载真实商品。";
            _login.IsVisible = true;
            return;
        }
        _login.IsVisible = false;
        if (Environment.GetEnvironmentVariable("ESHOP_CATALOG_FORMAL_ACCEPTANCE") == "1")
        {
            var services = Handler.MauiContext.Services;
            services.GetRequiredService<Services.AppEnvironment.IAppEnvironmentService>().UpdateDependencies(false);
            var navigation = services.GetRequiredService<INavigationService>();
            await services.GetRequiredService<IShopContext>().SetShopAsync(_shop);
            var shell = new AppShell(navigation);
            shell.ApplySession(user);
            var main = shell.Items.Single(item => item.Route == "Main");
            main.CurrentItem = main.Items.First(section => section.Items.Any(content => content.Route == "Catalog"));
            Window.Title = "街商汇 · 正式 Catalog 验收";
            Window.Page = shell;
            return;
        }
        var scope = _customers.Current.Scope;
        var page = await _directory.GetStoreProductsAsync(_shop, false, 0, null, CancellationToken.None);
        var bundles = await _commerce.GetStoreBundleOptionsAsync(_shop, CancellationToken.None);
        if (!_customers.IsCurrent(scope)) throw new InvalidOperationException("客户已切换，请重新加载。");
        var products = page.Data.Where(p => p.Published).Select(p => new CatalogItem
        {
            Id = p.Id, ShopId = _shop, ProductKey = p.ProductKey, Name = p.Name, Description = p.Description,
            Price = p.Price, Variants = p.Variants, AvailableStock = p.AvailableStock
        }).Concat(bundles.Where(b => b.CanPurchase).Select(b => new CatalogItem
        { ShopId = _shop, Name = b.Name, Description = b.Contents, Price = b.TotalPrice, Bundle = b, AvailableStock = b.AvailableStock })).ToArray();
        _cards.Children.Clear(); _cards.RowDefinitions.Clear();
        for (var i = 0; i < (products.Length + 2) / 3; i++) _cards.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var command = new Command<CatalogItem>(async item => await AddAsync(item));
        for (var i = 0; i < products.Length; i++)
            _cards.Add(new ProductTemplate { BindingContext = products[i], AddToCartCommand = command }, i % 3, i / 3);
        var cart = await _commerce.GetStoreCartAsync(_shop, CancellationToken.None);
        await SaveAsync("baseline", cart);
        RenderCart(cart);
        _status.Text = $"真实账号：{user.PreferredUsername} · 店铺 {_shop} · 已加载 {page.Data.Count} 个单品、{bundles.Length} 个组合。可开始加购。";
    }

    private async Task AddAsync(CatalogItem item)
    {
        if (_busy || item is null) return;
        _busy = true; _cards.IsEnabled = false;
        try
        {
            var scope = _customers.Current.Scope;
            var before = await _commerce.GetStoreCartAsync(_shop, CancellationToken.None);
            await CatalogQuickAddService.AddAsync(item, null, _commerce, () => _customers.IsCurrent(scope));
            var after = await _commerce.GetStoreCartAsync(_shop, CancellationToken.None);
            var step = item.Bundle is null ? $"single-{++_singleClicks}" : $"bundle-{++_bundleClicks}";
            await SaveAsync(step + "-before", before); await SaveAsync(step + "-after", after);
            RenderCart(after);
            _status.Text = $"后端已确认：{item.Name} · {(item.Bundle is null ? "单品加一件" : "完整组合加一组")} · 本窗口已加购单品 {_singleClicks} 次、组合 {_bundleClicks} 次。";
        }
        catch (Exception error) { _status.Text = "加购未通过：" + error.Message; }
        finally { _busy = false; _cards.IsEnabled = true; }
    }

    private Task SaveAsync(string step, StoreCart cart) => File.WriteAllTextAsync(Path.Combine(_evidence, step + ".json"),
        JsonSerializer.Serialize(cart, EShopJsonSerializerContext.Default.StoreCart));

    private void RenderCart(StoreCart cart)
    {
        var singles = cart.Items.Where(i => i.BundleId is null).Sum(i => i.Quantity);
        var groups = cart.Items.Where(i => i.BundleId is not null).Sum(i => i.Quantity);
        var physical = singles + cart.Items.Where(i => i.BundleId is not null).Sum(i => (long)i.Quantity * i.Components.Sum(p => (long)p.Quantity));
        _cart.Text = $"真实购物车：单品 {singles} 件、组合 {groups} 组，实物共 {physical} 件 · 版本 {cart.Revision}\n" +
            string.Join("\n", cart.Items.Select(i => i.BundleId is null ? $"{i.Name} × {i.Quantity} 件" : $"{i.Name} × {i.Quantity} 组（每组 {i.Contents}）"));
    }
}
#endif
