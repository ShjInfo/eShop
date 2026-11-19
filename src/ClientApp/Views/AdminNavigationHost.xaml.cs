using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Views.Help;

namespace eShop.ClientApp.Views;

// Keep navigation outside each editor so its original binding context and controls survive toggling.
public partial class AdminNavigationHost : ContentView
{
    private const string SidebarExpandedPreference = "AdminSidebarExpanded";
    private static bool? _desktopSidebarExpanded;
    private static readonly AdminNavigationExpansionState ExpansionState = new(ReadPreference, SavePreference);

    private static bool DesktopSidebarExpanded =>
        _desktopSidebarExpanded ?? ReadPreference(SidebarExpandedPreference, true);

    private static bool ReadPreference(string key, bool fallback)
    {
        try { return Preferences.Default.Get(key, fallback); }
        catch (Exception error) when (IsPreferenceUnavailable(error))
        {
            System.Diagnostics.Debug.WriteLine($"Unable to read navigation preference {key}: {error}");
            return fallback;
        }
    }

    private static void SavePreference(string key, bool value)
    {
        try { Preferences.Default.Set(key, value); }
        catch (Exception error) when (IsPreferenceUnavailable(error))
        {
            System.Diagnostics.Debug.WriteLine($"Unable to save navigation preference {key}: {error}");
        }
    }

    private static bool IsPreferenceUnavailable(Exception error) =>
        error is UnauthorizedAccessException or IOException ||
        error is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80070005) };

    internal static AdminNavigationViewModel CreateNavigation()
        => new(DesktopSidebarExpanded, ExpansionState);

    private readonly ContentPage _owner;
    private readonly AdminNavigationViewModel _navigation;
    private readonly Func<string, Task> _navigate;
    private string _currentSection;
    private bool _navigating;
    private readonly bool _navigateCurrent;

    public AdminNavigationHost(ContentPage owner, View editor, AdminNavigationViewModel navigation,
        Func<string, Task> navigate, string currentSection = null, bool navigateCurrent = false)
    {
        _owner = owner;
        _navigation = navigation;
        _navigate = navigate;
        _currentSection = currentSection;
        _navigateCurrent = navigateCurrent;
        InitializeComponent();
        BindingContext = navigation;
        editor.SetBinding(BindingContextProperty, new Binding(nameof(BindingContext), source: owner));
        EditorContainer.Content = editor;
        SizeChanged += (_, _) => navigation.SetViewport(Width);
        owner.Appearing += (_, _) => RefreshAccess();
    }

    public static void WrapChild(ContentPage owner, string section, bool navigateCurrent = false)
    {
        var editor = owner.Content;
        owner.Content = null;
        var navigation = CreateNavigation();
        owner.Content = new AdminNavigationHost(owner, editor, navigation,
            key => NavigateAsync(navigation, key, CurrentShopId(owner),
                owner.BindingContext is ShopOperationsViewModel { SelectedShop.Direct: true } ||
                owner is ShopPurchasingView { DirectShop: true } or ShopFinancePage { DirectShop: true },
                (owner as ShopFinancePage)?.CurrentHelpContext), section, navigateCurrent);
    }
    internal void UpdateCurrentSection(string section)
    {
        _currentSection=section;
        _navigation.SetCurrentSection(section);
    }

    private static int? CurrentShopId(ContentPage owner)=>owner is ShopPurchasingView purchasing ? purchasing.ShopId
        : owner is ShopFinancePage finance ? finance.ShopId : owner.BindingContext switch
    {
        ShopWorkspaceViewModel vm when !vm.IsCustomerBrowse&&vm.CurrentShop?.CanManage==true=>vm.CurrentShop.Id,
        ShopProductMetadataViewModel vm=>vm.CurrentShop?.Id,
        CurrencySettingsViewModel vm=>vm.CurrentShop?.Id,
        ShopSuppliersViewModel vm=>vm.CurrentShop?.Id,
        ShopCouponsViewModel vm=>vm.CurrentShop?.Id,
        ShopPromotionsViewModel vm=>vm.CurrentShop?.Id,
        ShopProductReviewsViewModel vm=>vm.CurrentShop?.Id,
        ShopAttributeDefinitionsViewModel vm=>vm.CurrentShop?.Id,
        ShopBundlesViewModel vm=>vm.CurrentShop?.Id,
        ShopOperationsViewModel vm when vm.SelectedShop is { Direct: false } shop => shop.Id,
        _=>null
    };
    internal static async Task NavigateAsync(AdminNavigationViewModel navigation, string key, int? shopId = null, bool directShop = false, HelpContext helpContext = null)
    {
        var item = navigation.Select(key);
        if (item is null) return;
        navigation.SetCurrentSection(key);
        var shell = Shell.Current;
        if (key == "help-center")
        {
            var parameters = new ShellNavigationQueryParameters();
            if (helpContext is not null)
                parameters[HelpCenterPage.ContextParameter] = helpContext;
            await shell.GoToAsync(HelpCenterPage.Route, parameters);
            return;
        }
        var root = shell.CurrentItem.CurrentItem.CurrentItem.Route;
        var destination = $"//Main/{root}";
        // The maintenance tab owns logs; editors and other lists are siblings above it.
        if (item.Route is null)
            destination += root == "PlatformMaintenance"
                ? $"/AdminEditor?section={Uri.EscapeDataString(key)}"
                : $"?section={Uri.EscapeDataString(key)}";
        else if (key != "logs" || root != "PlatformMaintenance")
        {
            var route=item.Route;var currentShop=shopId??eShop.ClientApp.Services.Theme.CurrencyDisplayState.Current.LastShopId;
            var operations = key is "shop-pos" or "shop-payment-qrs" or "shop-orders" or "shop-returns" or "shop-finance-inventory" or "shop-purchases" or "shop-payables" or "shop-inventory-reports"
                or "shop-finance-cashflow" or "shop-finance-analysis"
                or "shop-finance-accounting" or "shop-finance-vouchers" or "shop-finance-reports" or "shop-finance-close";
            if (operations && directShop)
                route += "&direct=true";
            else if ((operations || key is "shop-currency" or "shop-suppliers" or "shop-coupons" or "shop-bundles"
                or "shop-product-reviews" or "shop-product-attributes" or "shop-promotion-bundles"
                or "shop-full-reductions" or "shop-limited-discounts" or "shop-direct-discounts" or "shop-free-offers"
                or "shop-offer-previews" or "shop-trials" or "shop-lotteries") && currentShop.HasValue)
                route+=$"{(route.Contains('?') ? '&' : '?')}shopId={currentShop.Value}";
            destination += $"/{route}";
        }
        await shell.GoToAsync(destination);
    }

    private void RefreshAccess()
    {
        _navigation.RestoreGroupExpansion();
        var shell = Shell.Current as AppShell;
        _navigation.ConfigureAccess(shell?.IsPlatformAdmin == true, shell?.IsShopAdmin == true, shell?.ShopStaffOnly == true);
        _navigation.RestoreExpanded(DesktopSidebarExpanded);
        if (_currentSection is not null)
            _navigation.SetCurrentSection(_currentSection, revealGroup: false);
        _navigation.SetViewport(Width);
    }

    private void OnToggleNavigationClicked(object sender, EventArgs e)
    {
        _navigation.ToggleSidebar();
        if (!_navigation.IsNarrow)
        {
            _desktopSidebarExpanded = _navigation.IsExpanded;
            SavePreference(SidebarExpandedPreference, _navigation.IsExpanded);
        }
    }

    private void OnDismissNavigationTapped(object sender, TappedEventArgs e) => _navigation.CloseOverlay();

    private async void OnSectionClicked(object sender, EventArgs e)
    {
        if (_navigating || sender is not Button { CommandParameter: string key })
            return;
        if (key == AdminNavigationViewModel.ShopGroupKey||key==AdminNavigationViewModel.ProductTemplateGroupKey
            ||key==AdminNavigationViewModel.SystemMaintenanceGroupKey||key==AdminNavigationViewModel.CustomerGroupKey
            ||key==AdminNavigationViewModel.ShopProductGroupKey||key==AdminNavigationViewModel.ShopOrderGroupKey
            ||key==AdminNavigationViewModel.ShopFinanceGroupKey||key==AdminNavigationViewModel.ShopCustomerGroupKey
            ||key==AdminNavigationViewModel.ShopPromotionGroupKey)
        {
            // The group header is synthetic; it never appears in VisibleItems.
            if (!_navigation.MenuItems.Any(item => item.Key == key))
                return;
            if(key==AdminNavigationViewModel.ShopGroupKey)_navigation.ToggleShopGroup();
            else if(key==AdminNavigationViewModel.ProductTemplateGroupKey)_navigation.ToggleProductTemplateGroup();
            else if(key==AdminNavigationViewModel.SystemMaintenanceGroupKey)_navigation.ToggleSystemMaintenanceGroup();
            else if(key==AdminNavigationViewModel.CustomerGroupKey)_navigation.ToggleCustomerGroup();
            else if(key==AdminNavigationViewModel.ShopProductGroupKey)_navigation.ToggleShopProductGroup();
            else if(key==AdminNavigationViewModel.ShopOrderGroupKey)_navigation.ToggleShopOrderGroup();
            else if(key==AdminNavigationViewModel.ShopFinanceGroupKey)_navigation.ToggleShopFinanceGroup();
            else if(key==AdminNavigationViewModel.ShopCustomerGroupKey)_navigation.ToggleShopCustomerGroup();
            else _navigation.ToggleShopPromotionGroup();
            return;
        }
        // Children now live under their group header instead of being flattened into
        // MenuItems, so membership must be checked against VisibleItems.
        if (!_navigation.VisibleItems.Any(item => item.Key == key))
            return;
        _navigation.CloseOverlay();
        if (key == _currentSection && !_navigateCurrent)
            return;
        try
        {
            _navigating = true;
            await _navigate(key);
        }
        catch (Exception)
        {
            await _owner.DisplayAlertAsync("维护导航", "页面打开失败，请重试。", "确定");
        }
        finally { _navigating = false; }
    }
}
