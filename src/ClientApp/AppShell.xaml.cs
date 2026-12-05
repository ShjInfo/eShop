using eShop.ClientApp.Services;
using eShop.ClientApp.Views;

namespace eShop.ClientApp;

public partial class AppShell : Shell
{
    private readonly INavigationService _navigationService;
    public bool IsAuthenticated { get; private set; }
    public bool IsPlatformAdmin { get; private set; }
    public bool IsShopAdmin { get; private set; }
    public bool ShopStaffOnly { get; private set; }

    public AppShell(INavigationService navigationService)
    {
        _navigationService = navigationService;

        InitializeRouting();
        InitializeComponent();
        PageContextHeader.Enable(Application.Current);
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
        if (!value)
        {
            SetPlatformAdmin(false);
            SetShopAdmin(false);
            ClearCommunityMaintenance();
        }

        var loginItem = Items.FirstOrDefault(item => item.Route == "Login");
        if (loginItem is not null) loginItem.IsVisible = !value;
        var mainItem = Items.FirstOrDefault(item => item.Route == "Main");
        if (mainItem is not null) mainItem.IsVisible = true;
        OnPropertyChanged(nameof(IsAuthenticated));
    }

    public void ApplySession(eShop.ClientApp.Models.User.UserInfo user)
    {
        var isAuthenticated = !user.IsGuestIdentity && !string.IsNullOrWhiteSpace(user.UserId);
        ApplySession(isAuthenticated, user.Roles);
    }

    internal void ApplySession(bool isAuthenticated, IEnumerable<string> roles)
    {
        SetAuthenticationState(isAuthenticated);
        if (!isAuthenticated) return;

        var tab = Services.Navigation.ManagementNavigationPolicy.GetTab(roles);
        SetPlatformAdmin(tab == Services.Navigation.ManagementTab.Maintenance);
        SetShopAdmin(tab == Services.Navigation.ManagementTab.Operations);
        _ = RefreshMaintenanceAccessAsync();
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
    internal void RemoveCatalogRegistrationPages()
    {
        var catalog = Items.FirstOrDefault(item => item.Route == "Main")?.Items
            .FirstOrDefault(section => section.Items.Any(content => content.Route == "Catalog"));
        if (catalog is null) return;

        // The inactive tab keeps its own stack when login navigates to Map.
        var registrationPages = catalog.Navigation.NavigationStack.OfType<RegistrationView>().ToArray();
        foreach (var page in registrationPages)
            catalog.Navigation.RemovePage(page);
    }

    public void SetPlatformAdmin(bool value)
    {
        if (IsPlatformAdmin == value) return;
        IsPlatformAdmin = value;
        OnPropertyChanged(nameof(IsPlatformAdmin));
        OnPropertyChanged(nameof(CanMaintain));
    }

    public void SetShopAdmin(bool value, bool staffOnly = false)
    {
        if (IsShopAdmin == value && ShopStaffOnly == staffOnly) return;
        IsShopAdmin = value;
        ShopStaffOnly = staffOnly;
        OnPropertyChanged(nameof(ShopStaffOnly));
        OnPropertyChanged(nameof(IsShopAdmin));
    }
    public Task SelectAccountTabAsync() => GoToAsync("Registration");

    private static void InitializeRouting()
    {
        //Routing.RegisterRoute("Login", typeof(LoginView));
        Routing.RegisterRoute("Filter", typeof(FiltersView));
        Routing.RegisterRoute("ViewCatalogItem", typeof(CatalogItemView));
        Routing.RegisterRoute("ShopCatalogItem", typeof(ShopCatalogItemView));
        Routing.RegisterRoute("MyOrders", typeof(MyOrdersView));
        Routing.RegisterRoute("Settings", typeof(SettingsView));
        Routing.RegisterRoute("AccountDevices",typeof(AccountDevicesView));
        Routing.RegisterRoute("Notifications", typeof(NotificationsView));
        Routing.RegisterRoute("OrderDetail", typeof(OrderDetailView));
        Routing.RegisterRoute("Checkout", typeof(CheckoutView));
        Routing.RegisterRoute("Registration", typeof(RegistrationView));
        Routing.RegisterRoute("ShopApplication", typeof(ShopApplicationView));
        Routing.RegisterRoute("ShopApplicationResult", typeof(ShopApplicationResultView));
        Routing.RegisterRoute("ShopBundles",typeof(ShopBundlesView));
        Routing.RegisterRoute("ShopAttributeDefinitions",typeof(ShopAttributeDefinitionsView));
        Routing.RegisterRoute("ShopProductReviews",typeof(ShopProductReviewsView));
        Routing.RegisterRoute("ShopCoupons",typeof(ShopCouponsView));
        Routing.RegisterRoute("ShopPromotions",typeof(ShopPromotionsView));
        Routing.RegisterRoute("ShopSuppliers",typeof(ShopSuppliersView));
        Routing.RegisterRoute("CurrencySettings",typeof(CurrencySettingsView));
        Routing.RegisterRoute("ShopBusinessHours",typeof(ShopBusinessHoursView));
        Routing.RegisterRoute("ShopLocation",typeof(ShopLocationView));
        Routing.RegisterRoute("GovernanceCommittee", typeof(eShop.ClientApp.Views.Governance.CommitteeView));
        Routing.RegisterRoute("GovernanceLedger", typeof(eShop.ClientApp.Views.Governance.LedgerView));
        Routing.RegisterRoute("ShopWorkspace", typeof(ShopWorkspaceView));
        Routing.RegisterRoute("DataExport", typeof(DataExportView));
        Routing.RegisterRoute("ShopOperationsWorkspace", typeof(ShopOperationsView));
        Routing.RegisterRoute("ShopPurchasingWorkspace", typeof(ShopPurchasingView));
        Routing.RegisterRoute("ShopFinanceCashflow", typeof(ShopFinanceCashflowView));
        Routing.RegisterRoute("ShopPos", typeof(ShopPosView));
        Routing.RegisterRoute("ShopInventoryOpening", typeof(ShopInventoryOpeningView));
        Routing.RegisterRoute("ShopOpeningRecords", typeof(ShopOpeningRecordsView));
        Routing.RegisterRoute("ShopOpeningManagement", typeof(ShopOpeningManagementView));
        Routing.RegisterRoute("ShopBackups", typeof(ShopBackupView));
        Routing.RegisterRoute("ShopServiceCosts", typeof(ShopServiceCostsView));
        Routing.RegisterRoute("ShopFinancialServices", typeof(ShopFinancialServicesView));
        Routing.RegisterRoute("FinancialAdvisorWorkspace", typeof(FinancialAdvisorWorkspaceView));
        Routing.RegisterRoute("CommunityCaptainWorkspace", typeof(CommunityCaptainWorkspaceView));
        Routing.RegisterRoute("PlatformExpenses", typeof(PlatformExpensesView));
        Routing.RegisterRoute("CommunityExpenses", typeof(CommunityExpensesView));
        Routing.RegisterRoute("TradeReminders", typeof(TradeReminderPage));
        Routing.RegisterRoute("CommunityService", typeof(CommunityServiceView));
        Routing.RegisterRoute("FinancialAdvisorDirectory", typeof(FinancialAdvisorDirectoryView));
        Routing.RegisterRoute("LedgerRecognitionRules", typeof(LedgerRecognitionRulesPage));
        Routing.RegisterRoute("ShopPaymentQr", typeof(ShopPaymentQrView));
        Routing.RegisterRoute("ShopFinanceAnalysis", typeof(ShopFinanceAnalysisView));
        Routing.RegisterRoute("ShopFinanceAccounting", typeof(ShopFinanceAccountingView));
        Routing.RegisterRoute("ShopFinanceVouchers", typeof(ShopFinanceVouchersView));
        Routing.RegisterRoute("ShopFinanceReports", typeof(ShopFinanceReportsView));
        Routing.RegisterRoute("ShopFinancePeriodClose", typeof(ShopFinancePeriodCloseView));
        Routing.RegisterRoute(Views.Help.HelpCenterPage.Route, typeof(Views.Help.HelpCenterPage));
        Routing.RegisterRoute("ShopProductMetadata",typeof(ShopProductMetadataView));
        Routing.RegisterRoute("RepeatPurchase", typeof(RepeatPurchasePage));
        Routing.RegisterRoute("StoreCheckout", typeof(StoreCheckoutView));
        Routing.RegisterRoute(Services.Basket.CustomerCartNavigation.Route, typeof(CustomerCartPage));
        Routing.RegisterRoute("ShopApplicationReview", typeof(ShopApplicationReviewView));
        Routing.RegisterRoute("PlatformShopList", typeof(PlatformShopListView));
        Routing.RegisterRoute("PlatformCustomerList", typeof(PlatformCustomerListView));
        Routing.RegisterRoute("PlatformCustomerRole",typeof(PlatformCustomerRoleView));
        Routing.RegisterRoute("PlatformShopCategory", typeof(PlatformShopCategoryView));
        Routing.RegisterRoute("PlatformProductList",typeof(PlatformProductListView));
        Routing.RegisterRoute("PlatformProductCategory",typeof(PlatformProductCategoryView));
        Routing.RegisterRoute("PlatformProductTag",typeof(PlatformProductTagView));
        Routing.RegisterRoute("PlatformProductBrand",typeof(PlatformProductBrandView));
        Routing.RegisterRoute("PlatformActivityList", typeof(PlatformActivityListView));
        Routing.RegisterRoute("AdminEditor", typeof(AdminView));
        Routing.RegisterRoute("PlatformLogList", typeof(PlatformLogListView));
        Routing.RegisterRoute("PlatformShopDetail", typeof(PlatformShopDetailView));
        Routing.RegisterRoute("ShopAgreementAdmin", typeof(ShopAgreementAdminView));
        Routing.RegisterRoute("MessageSettings", typeof(MessageSettingsView));
        Routing.RegisterRoute("FestivalCalendar", typeof(PlatformFestivalView));
        Routing.RegisterRoute("ShopRegistration", typeof(ShopRegistrationView));
    }
}
