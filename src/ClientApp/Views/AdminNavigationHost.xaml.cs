using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Views.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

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
    private CancellationTokenSource _openingScope;
    private ShopOperationsTarget _openingTarget;
    private ShopCapabilitiesDto _openingState;
    private readonly ShopAdminHeaderView _shopHeader;
    private readonly CustomerHeaderView _platformHeader;
    private PosFocusController _posFocus;

    public AdminNavigationHost(ContentPage owner, View editor, AdminNavigationViewModel navigation,
        Func<string, Task> navigate, string currentSection = null, bool navigateCurrent = false)
    {
        _owner = owner;
        PageContextHeader.SetCustom(owner);
        _navigation = navigation;
        _navigate = navigate;
        _currentSection = currentSection;
        _navigateCurrent = navigateCurrent;
        InitializeComponent();
        BindingContext = navigation;
        ResumeOpeningButton.IsVisible=owner is not ShopInventoryOpeningView;
        // This workspace supplies its own navigation and page heading on every maintenance page.
        Shell.SetBackButtonBehavior(owner,new BackButtonBehavior {IsVisible=false,IsEnabled=false});
        Shell.SetNavBarHasShadow(owner,false);
        Shell.SetNavBarIsVisible(owner,true);
        var platformMaintenance=Shell.Current?.CurrentItem?.CurrentItem?.CurrentItem?.Route=="PlatformMaintenance";
        if(AdminNavigationViewModel.IsShopWorkspaceSection(currentSection,platformMaintenance)
            ||!platformMaintenance&&(owner is ShopInventoryOpeningView||owner is AdminView&&(Shell.Current as AppShell)?.IsShopAdmin==true))
        {
            _shopHeader=PageContextHeader.Operations(owner,()=>CurrentShopId(owner),
                ()=>owner is ShopInventoryOpeningView opening?opening.ConfirmLeavingOpeningAsync():Task.FromResult(true));
        }
        else
        {
            // Platform maintenance uses the same customer actions as the platform map/catalog.
            _platformHeader=PageContextHeader.Customer(owner);
        }
        if(owner is ShopInventoryOpeningView)SetPageHeader(owner.Title,null);
        else if(_shopHeader is null&&navigateCurrent&&!string.IsNullOrWhiteSpace(owner.Title))SetPageHeader(owner.Title,"平台维护");
        editor.SetBinding(BindingContextProperty, new Binding(nameof(BindingContext), source: owner));
        EditorContainer.Content = editor;
        if(Content is Grid root&&EditorContainer.Parent is Grid body&&HeaderTitle.Parent is Grid tools&&tools.Parent is View toolbar)
        {
            _posFocus=new PosFocusController(owner,root,toolbar,body,EditorContainer,
                ()=>_shopHeader?.ShopDisplayName??"街商汇");
            _posFocus.AttachToHeader();
            if(owner is ShopFinancePage finance)_posFocus.StateChanged+=finance.NotifyWorkspaceChromeChanged;
        }
        SizeChanged += (_, _) => navigation.SetViewport(Width);
        owner.Appearing += async (_, _) =>
        {
            RefreshAccess();
            if(_shopHeader is not null)await _shopHeader.ActivateAsync();
            else await RefreshPlatformHeaderAsync();
            await RefreshOpeningAccessAsync();
        };
        owner.Disappearing += (_,_)=>{_openingScope?.Cancel();_shopHeader?.Deactivate();};
    }

    public static void WrapChild(ContentPage owner, string section, bool navigateCurrent = false)
    {
        var editor = owner.Content;
        owner.Content = null;
        var navigation = CreateNavigation();
        owner.Content = new AdminNavigationHost(owner, editor, navigation,
            key => NavigateAsync(navigation, key, CurrentShopId(owner),
                owner.BindingContext is ShopOperationsViewModel { SelectedShop.Direct: true } ||
                owner is ShopPurchasingView { DirectShop: true } or ShopFinancePage { DirectShop: true } or ShopBackupView {DirectShop:true},
                (owner as ShopFinancePage)?.CurrentHelpContext), section, navigateCurrent);
    }
    internal void UpdateCurrentSection(string section)
    {
        _currentSection=section;
        _navigation.SetCurrentSection(section);
    }

    internal void SetPageHeader(string title,string shopName)
    {
        HeaderTitle.Text=title;
        HeaderContext.Text=_shopHeader is null?shopName??"":"";
    }
    internal void RefreshShopHeader(){_posFocus?.RefreshIdentity();_ = _shopHeader?.RefreshAsync();}
    internal void AttachPageHelp(View help)
    {
        if(HeaderTitle.Parent is not Grid tools)return;
        if(help.Parent is Layout previous)previous.Children.Remove(help);
        var span=Grid.GetColumnSpan(HeaderTitle);
        tools.Children.Remove(HeaderTitle);
        var title=new HorizontalStackLayout {Spacing=8,VerticalOptions=LayoutOptions.Center,Children={HeaderTitle,help}};
        Grid.SetColumn(title,1);Grid.SetColumnSpan(title,span);tools.Children.Add(title);
    }
    internal bool RestorePosChrome()=>_posFocus?.Restore()==true;
    internal bool IsPosChromeCollapsed=>_posFocus?.IsCollapsed==true;
    internal void CollapsePosChrome()=>_posFocus?.Collapse();

    private async Task RefreshPlatformHeaderAsync()
    {
        if(_platformHeader is null)return;
        var services=_owner.Handler?.MauiContext?.Services??Application.Current?.Handler?.MauiContext?.Services;
        if(services?.GetService<CatalogViewModel>() is not {} customer)return;
        // A platform workspace has no selected browsing shop; the reviewed shop is only a resource.
        services.GetService<IShopContext>()?.ClearShop();
        _platformHeader.BindingContext=customer;
        try{await customer.RefreshHeaderAsync(forceSessionRefresh:false,showConnection:false);}
        catch(Exception error){System.Diagnostics.Debug.WriteLine($"Platform header unavailable: {error.GetType().Name}");}
    }

    private static int? CurrentShopId(ContentPage owner)=>owner is ShopPurchasingView purchasing ? purchasing.ShopId
        : owner is Governance.CommitteeView committee ? committee.ShopId
        : owner is Governance.LedgerView ledger ? ledger.ShopId
        : owner is ShopBackupView backup ? backup.ShopId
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
            var route=item.Route;var currentShop=shopId??shell.Handler?.MauiContext?.Services.GetService<eShop.ClientApp.Services.Shops.IShopContext>()?.CurrentShopId;
            var operations = key is "shop-pos" or "shop-payment-qrs" or "shop-orders" or "shop-returns" or "shop-finance-inventory" or "shop-purchases" or "shop-payables" or "shop-inventory-reports"
                or "shop-finance-cashflow" or "shop-finance-analysis" or "shop-finance-inventory-opening" or "shop-opening-management" or "shop-backups"
                or "shop-finance-accounting" or "shop-finance-vouchers" or "shop-finance-reports" or "shop-finance-close" or "shop-financial-services";
            if (operations && directShop)
            {
                route += (route.Contains('?')?'&':'?')+"direct=true";
                if(currentShop.HasValue)route+=$"&shopId={currentShop.Value}";
            }
            else if ((operations || key is "shop-currency" or "shop-suppliers" or "shop-coupons" or "shop-bundles"
                or "shop-product-reviews" or "shop-product-attributes" or "shop-promotion-bundles"
                or "shop-full-reductions" or "shop-limited-discounts" or "shop-direct-discounts" or "shop-free-offers"
                or "shop-offer-previews" or "shop-trials" or "shop-lotteries"
                or "shop-governance-committee" or "shop-platform-ledger") && currentShop.HasValue)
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

    private async Task RefreshOpeningAccessAsync()
    {
        _openingScope?.Cancel();_openingScope?.Dispose();
        _openingScope=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=_openingScope.Token;
        _openingTarget=null;_openingState=null;
        _navigation.ConfigureOpeningAccess(null);
        try
        {
            var services=_owner.Handler?.MauiContext?.Services??Application.Current?.Handler?.MauiContext?.Services;
            var service=services?.GetService<ShopRegistrationService>();
            if(service is null)return;
            ShopOperationsTarget target=null;
            if(CurrentShopId(_owner) is {} id)
                target=new(id,"本店",_owner is ShopFinancePage {DirectShop:true} or ShopPurchasingView {DirectShop:true} or ShopBackupView {DirectShop:true}
                    ||_owner.BindingContext is ShopOperationsViewModel {SelectedShop.Direct:true});
            else
            {
                var shops=await service.GetOperationsDirectoryAsync(ct);
                var owned=shops.Where(s=>s.Role=="Owner").ToArray();
                var selected=owned.Length==1?owned[0]:shops.Count==1?shops[0]:null;
                if(selected is not null)target=new(selected.Id,selected.Name,false);
            }
            if(target is null)return;
            var state=await service.GetOperationAsync<ShopCapabilitiesDto>(target,"/capabilities",ct);
            ct.ThrowIfCancellationRequested();
            _openingTarget=target;_openingState=state;
            _navigation.ConfigureOpeningAccess(state);
        }
        catch(OperationCanceledException) { }
        catch(Exception) {if(!ct.IsCancellationRequested)_navigation.ConfigureOpeningAccess(null);}
    }

    private async void OnResumeOpeningClicked(object sender,EventArgs e)
    {
        if(_navigating||_owner is ShopInventoryOpeningView)return;
        try
        {
            _navigating=true;
            await RefreshOpeningAccessAsync();
            if(!_navigation.CanContinueOpening||_openingTarget is not {} shop)
            {
                await _owner.DisplayAlertAsync("开店设置","暂时无法继续开店设置。本店可能已完成启用，或当前账号没有店主权限，请刷新后重试。","知道了");
                return;
            }
            _navigation.CloseOverlay();
            // Replace the current editor rather than stacking another opening page on every return.
            var root=Shell.Current.CurrentItem.CurrentItem.CurrentItem.Route;
            await Shell.Current.GoToAsync($"//Main/{root}/ShopInventoryOpening?shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");
        }
        catch(Exception)
        {
            await _owner.DisplayAlertAsync("开店设置","开店向导打开失败，请重试。","知道了");
        }
        finally {_navigating=false;}
    }

    private async Task<bool> AllowOpeningNavigationAsync(string key)
    {
        if(!ShopOpeningAccess.IsBusinessMenu(key)&&key!="shop-products")return true;
        await RefreshOpeningAccessAsync();
        var access=ShopOpeningAccess.Menu(key,_openingState);
        if(!access.Restricted)return true;
        var options=new List<string>();
        if(_openingState is {InventoryEnabled:false,Role:"Owner",WriteMode:not 2}&&_openingTarget is not null)
            options.Add("继续开店设置");
        if(access.CanRead)options.Add("只读查看");
        if(options.Count==0){await _owner.DisplayAlertAsync("当前功能暂不可办理",access.Message,"知道了");return false;}
        var choice=await _owner.DisplayActionSheetAsync(access.Message,"取消",null,options.ToArray());
        if(choice=="继续开店设置")
        {
            var shop=_openingTarget;
            await Shell.Current.GoToAsync($"ShopInventoryOpening?shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");
        }
        return choice=="只读查看";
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
            ||key==AdminNavigationViewModel.ShopPromotionGroupKey||key==AdminNavigationViewModel.PlatformAffairsGroupKey)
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
            else if(key==AdminNavigationViewModel.ShopPromotionGroupKey)_navigation.ToggleShopPromotionGroup();
            else _navigation.TogglePlatformAffairsGroup();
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
            if(!await AllowOpeningNavigationAsync(key))return;
            await _navigate(key);
        }
        catch (Exception)
        {
            await _owner.DisplayAlertAsync("维护导航", "页面打开失败，请重试。", "确定");
        }
        finally { _navigating = false; }
    }
}
