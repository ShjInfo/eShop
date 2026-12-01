#if DEBUG && WINDOWS
using System.Text.Json;
using eShop.ClientApp.Models.Token;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views.Development;

// Opt-in Windows-only UI for changing scope without dismissing the real detail page.
internal static class DetailScopeAcceptance
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("ESHOP_DETAIL_SCOPE_ACCEPTANCE") == "1";
    internal static readonly string Evidence = Environment.GetEnvironmentVariable("ESHOP_DETAIL_SCOPE_EVIDENCE")
        ?? Path.Combine(FileSystem.CacheDirectory, "detail-scope-acceptance");

    internal static void Log(string action, CustomerContext customers, CatalogItemViewModel detail = null)
    {
        Directory.CreateDirectory(Evidence);
        File.AppendAllText(Path.Combine(Evidence, "events.jsonl"), JsonSerializer.Serialize(new
        {
            at = DateTimeOffset.Now, action, customer = customers.Current.Name,
            authenticated = customers.Current.Scope.IsAuthenticated, currentShop = customers.CurrentShop?.Id,
            detailShop = detail?.DetailShopId, detailName = detail?.HeaderName,
            count = detail?.ShopCartCount, enabled = detail?.CanEditShopCart
        }) + Environment.NewLine);
    }
}

// Entirely in-memory settings and tokens; never reads or overwrites the normal Windows session.
internal sealed class DetailScopeAcceptanceSettings : ISettingsService
{
    public DetailScopeAcceptanceSettings() { }
    private UserToken _token;
    public bool UseMocks { get; set; }
    public string DefaultEndpoint { get; set; } = "http://127.0.0.1:11636";
    public string RegistrationEndpoint { get; set; } = "https://localhost:5243";
    public string ClientId { get; set; } = "maui";
    public string ClientSecret { get; set; } = "secret";
    public string MachineId { get; } = "scope-acceptance-" + Guid.NewGuid().ToString("N");
    public string CallbackUri { get; set; } = "maui://authcallback";
    public string IdentityEndpointBase { get; set; } = "https://localhost:5243";
    public string GatewayCatalogEndpointBase { get; set; } = "http://127.0.0.1:11636";
    public string GatewayOrdersEndpointBase { get; set; } = "http://127.0.0.1:11636";
    public string GatewayBasketEndpointBase { get; set; } = "http://localhost:5221";
    public bool UseFakeLocation { get; set; }
    public string Latitude { get; set; } = "0";
    public string Longitude { get; set; } = "0";
    public bool AllowGpsLocation { get; set; }
    public bool DiagnosticsEnabled { get; set; }
    public string CatalogBackgroundColor { get; set; } = "#FFFFFF";
    public string CurrencyCode { get; set; } = "CNY";
    public string LanguageRegionCode { get; set; } = "zh-CN";
    public Task<UserToken> GetUserTokenAsync() => Task.FromResult(_token);
    public Task SetUserTokenAsync(UserToken token) { _token = token; return Task.CompletedTask; }
}

internal sealed class DetailScopeAcceptancePage : ContentPage
{
    public DetailScopeAcceptancePage()
    {
        Title = "旧详情作用域验收";
        var controls = new DetailScopeAcceptanceControls(null);
        Content = new VerticalStackLayout { Padding = 20, Spacing = 12, Children =
        {
            new Label { Text = "Windows · 旧详情作用域验收", FontSize = 24 },
            new Label { Text = "独立内存会话 · 仅本机后端 · 请手动登录测试账号，然后进入验收店。" },
            controls, Enter(1), Enter(2)
        } };
    }
    private Button Enter(int shop)
    {
        var button = new Button { Text = $"进入{(shop == 1 ? "A" : "B")}店正式 Catalog" };
        button.Clicked += async (_, _) =>
        {
            var services = Handler.MauiContext.Services;
            if (!services.GetRequiredService<CustomerContext>().Current.Scope.IsAuthenticated) return;
            button.IsEnabled = false;
            try
            {
                services.GetRequiredService<Services.AppEnvironment.IAppEnvironmentService>().UpdateDependencies(false);
                var user = await services.GetRequiredService<IIdentityService>().GetUserInfoAsync();
                await services.GetRequiredService<IShopContext>().SetShopAsync(shop);
                var shell = new AppShell(services.GetRequiredService<INavigationService>());
                shell.ApplySession(user);
                var main = shell.Items.Single(item => item.Route == "Main");
                main.CurrentItem = main.Items.First(section => section.Items.Any(content => content.Route == "Catalog"));
                Window.Page = shell;
            }
            catch (Exception error) { await DisplayAlertAsync("暂时无法进入验收店", error.Message, "确定"); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
}

internal sealed class DetailScopeAcceptanceControls : ContentView
{
    private readonly CatalogItemViewModel _detail;
    private readonly Label _status = new() { FontSize = 12, AutomationId = "ScopeAcceptanceStatus" };
    private readonly Entry _user = new() { Placeholder = "本机测试账号", WidthRequest = 160 };
    private readonly Entry _password = new() { Placeholder = "密码（仅本机输入）", IsPassword = true, WidthRequest = 180 };
    private readonly VerticalStackLayout _panel = new() { Spacing = 4, Padding = 8, BackgroundColor = Color.FromArgb("#FFF5D6") };
    private IServiceProvider _services;
    private CustomerContext _customers;
    private bool _busy;

    internal DetailScopeAcceptanceControls(CatalogItemViewModel detail)
    {
        _detail = detail;
        _panel.Children.Add(new Label { Text = "DEBUG 本机验收（保留当前详情）", FontSize = 12, FontAttributes = FontAttributes.Bold });
        var switches = new HorizontalStackLayout { Spacing = 6 };
        if (detail is not null)
        {
            switches.Children.Add(Action("切到 A 店", () => SwitchShop(1)));
            switches.Children.Add(Action("切到 B 店", () => SwitchShop(2)));
            switches.Children.Add(Action("执行旧购物车命令", async () => await detail.ViewShopCartCommand.ExecuteAsync(null)));
            switches.Children.Add(Action("退出当前客户", async () =>
            {
                if (!await _services.GetRequiredService<IIdentityService>().SignOutAsync())
                    throw new InvalidOperationException("退出失败");
            }));
            _panel.Children.Add(switches);
        }
        var login = new HorizontalStackLayout { Spacing = 6 };
        login.Children.Add(_user); login.Children.Add(_password);
        login.Children.Add(Action("登录／切换本机客户", async () =>
        {
            try
            {
                if (!await _services.GetRequiredService<IIdentityService>().SignInAsync(_user.Text ?? "", _password.Text ?? ""))
                    throw new InvalidOperationException("登录失败，请核对本机账号");
                if (_detail is not null) await SwitchShop(_detail.DetailShopId!.Value);
            }
            finally { _password.Text = ""; }
        }));
        _panel.Children.Add(login);
        _panel.Children.Add(_status);
        Content = _panel;
        Loaded += (_, _) =>
        {
            _services = Handler.MauiContext.Services;
            _customers = _services.GetRequiredService<CustomerContext>();
            _customers.Changed -= Changed; _customers.Changed += Changed;
            if (_detail is not null) { _detail.PropertyChanged -= DetailChanged; _detail.PropertyChanged += DetailChanged; }
            UpdateStatus();
        };
        Unloaded += (_, _) =>
        {
            if (_customers is not null) _customers.Changed -= Changed;
            if (_detail is not null) _detail.PropertyChanged -= DetailChanged;
        };
    }
    private Task SwitchShop(int id) => _services.GetRequiredService<IShopContext>().SetShopAsync(id);
    private void Changed() => Dispatcher.Dispatch(UpdateStatus);
    private void DetailChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateStatus();
    private void UpdateStatus()
    {
        if (_customers is null) return;
        _status.Text = $"当前客户：{(_customers.Current.Scope.IsAuthenticated ? _customers.Current.Name : "游客")}；当前店：{_customers.CurrentShop?.Name ?? "无"}" +
            (_detail is null ? "" : $"；旧详情：{_detail.HeaderName}；数量：{_detail.ShopCartCount}；购物车：{(_detail.CanEditShopCart ? "启用" : "禁用")}");
    }
    private Button Action(string text, Func<Task> action)
    {
        var button = new Button { Text = text, FontSize = 12, Padding = new Thickness(8, 2) };
        button.Clicked += async (_, _) =>
        {
            if (_busy || _services is null) return;
            _busy = true; button.IsEnabled = false;
            try
            {
                await action(); UpdateStatus();
                DetailScopeAcceptance.Log(text, _customers, _detail);
            }
            catch (Exception error) { UpdateStatus(); _status.Text += "；操作失败：" + error.Message; }
            finally { _busy = false; button.IsEnabled = true; }
        };
        return button;
    }
}
#endif
