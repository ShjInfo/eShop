using eShop.ClientApp.Services;
using eShop.ClientApp.Views;

namespace eShop.ClientApp;

public partial class AppShell : Shell
{
    private readonly INavigationService _navigationService;
    public bool IsAuthenticated { get; private set; }
    public bool IsPlatformAdmin { get; private set; }
    public bool IsShopAdmin { get; private set; }
    public string AccountTabRoute => IsAuthenticated ? "Account" : "LoginAccount";

    public AppShell(INavigationService navigationService)
    {
        _navigationService = navigationService;

        InitializeRouting();
        InitializeComponent();
        // CatalogView is the product landing page for both guest and signed-in sessions.
        var main = Items.FirstOrDefault(item => item.Route == "Main");
        if (main is not null)
        {
            CurrentItem = main;
        }
    }

    protected override async void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler is not null)
        {
            await _navigationService.InitializeAsync();
        }
    }

    public void SetAuthenticationState(bool value)
    {
        IsAuthenticated = value;
        var loginItem = Items.FirstOrDefault(item => item.Route == "Login");
        if (loginItem is not null) loginItem.IsVisible = !value;
        var mainItem = Items.FirstOrDefault(item => item.Route == "Main");
        if (mainItem is not null) mainItem.IsVisible = true;
        OnPropertyChanged(nameof(IsAuthenticated));
    }

    public Task ShowMainMapAsync()
    {
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var main = Items.FirstOrDefault(item => item.Route == "Main");
            if (main is not null) CurrentItem = main;
            await GoToAsync("//Main/Map");
        });
    }
    public void SetPlatformAdmin(bool value)
    {
        if (IsPlatformAdmin == value) return;
        IsPlatformAdmin = value;
        OnPropertyChanged(nameof(IsPlatformAdmin));
    }

    public void SetShopAdmin(bool value)
    {
        if (IsShopAdmin == value) return;
        IsShopAdmin = value;
        OnPropertyChanged(nameof(IsShopAdmin));
    }
    public Task SelectAccountTabAsync() => GoToAsync("Registration");

    private static void InitializeRouting()
    {
        //Routing.RegisterRoute("Login", typeof(LoginView));
        Routing.RegisterRoute("Filter", typeof(FiltersView));
        Routing.RegisterRoute("ViewCatalogItem", typeof(CatalogItemView));
        Routing.RegisterRoute("Basket", typeof(BasketView));
        Routing.RegisterRoute("Settings", typeof(SettingsView));
        Routing.RegisterRoute("Notifications", typeof(NotificationsView));
        Routing.RegisterRoute("OrderDetail", typeof(OrderDetailView));
        Routing.RegisterRoute("Checkout", typeof(CheckoutView));
        Routing.RegisterRoute("Registration", typeof(RegistrationView));
        Routing.RegisterRoute("GovernanceCommittee", typeof(eShop.ClientApp.Views.Governance.CommitteeView));
        Routing.RegisterRoute("GovernanceLedger", typeof(eShop.ClientApp.Views.Governance.LedgerView));
        Routing.RegisterRoute("ShopWorkspace", typeof(ShopWorkspaceView));
        Routing.RegisterRoute("DataExport", typeof(DataExportView));
    }
}
