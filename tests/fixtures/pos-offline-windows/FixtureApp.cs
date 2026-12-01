using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp;

// Explicit test build only. Production App.xaml.cs and startup are left untouched.
public partial class App : Application
{
    private readonly IServiceProvider _services;
    public App(IServiceProvider services) { _services = services; InitializeComponent(); Current.UserAppTheme = AppTheme.Light; }
    protected override Window CreateWindow(IActivationState activationState)
    {
        Console.Error.WriteLine("FixtureData=" + FileSystem.AppDataDirectory);
        var pos = new ShopPosView(_services.GetRequiredService<ShopRegistrationService>(), _services.GetRequiredService<IShopService>());
        var shell = new Shell { FlyoutBehavior = FlyoutBehavior.Disabled };
        shell.Items.Add(new ShellContent { Title = "POS离线验收店", Content = pos });
        return new Window(shell) { Title = "POS离线验收 合成数据", Width = 1280, Height = 850 };
    }
    public static void HandleAppActions(AppAction action) { }
}
