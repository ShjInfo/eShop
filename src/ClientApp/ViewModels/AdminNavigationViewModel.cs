using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.ViewModels;

public partial class AdminNavigationItem(string key,string title,string compactTitle,string group,string route=null) : ObservableObject
{
    public string Key {get;}=key;
    public string Title {get;}=title;
    public string CompactTitle {get;}=compactTitle;
    public string Group {get;}=group;
    public string Route {get;}=route;
    public string NavigationGlyph => Key switch
    {
        AdminNavigationViewModel.ShopGroupKey => "\uf54e",
        AdminNavigationViewModel.ShopProductGroupKey => "\uf1b2",
        AdminNavigationViewModel.ShopOrderGroupKey => "\uf03a",
        AdminNavigationViewModel.ShopFinanceGroupKey or AdminNavigationViewModel.PlatformFinanceGroupKey => "\uf09d",
        AdminNavigationViewModel.ShopCustomerGroupKey or AdminNavigationViewModel.CustomerGroupKey => "\uf0c0",
        AdminNavigationViewModel.ShopPromotionGroupKey => "\uf0a1",
        AdminNavigationViewModel.PlatformAffairsGroupKey => "\uf0ac",
        AdminNavigationViewModel.ProductTemplateGroupKey => "\uf00a",
        AdminNavigationViewModel.SystemMaintenanceGroupKey => "\uf013",
        AdminNavigationViewModel.CommunityGroupKey => "\uf015",
        _ => "\uf009"
    };
    public bool IsNavigationHighlighted => IsSelected || HasActiveChild;
    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(IsNavigationHighlighted));
    partial void OnHasActiveChildChanged(bool value) => OnPropertyChanged(nameof(IsNavigationHighlighted));
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isOpeningRestricted;
    [ObservableProperty] private string _displayTitle=title;

    // 视觉层级：母项（可折叠的分组头）与其子项。
    // 子项作为母项的 Children 挂在母项上，由母项的模板内部整块渲染 ——
    // 这样子项区能共享同一个背景与同一条导引线，不必靠相邻项拼接
    // （拼接会因列表间距留下断缝，导引线看起来是虚的）。
    [ObservableProperty] private bool _isGroupHeader;
    [ObservableProperty] private bool _isGroupExpanded;
    // 子树里有当前选中项。母项自己不指向任何页面，因此不复用 IsSelected —— 
    // IsSelected 专表「这一项本身就是当前页」，两者语义分开，样式才不会打架。
    [ObservableProperty] private bool _hasActiveChild;
    [ObservableProperty] private IReadOnlyList<AdminNavigationItem> _children=Array.Empty<AdminNavigationItem>();
    // 窄栏（收起态，约 64px）只显示两字简称，此时不能沿用展开态的左内边距与左对齐，
    // 否则文字会顶出可视宽度。由 ViewModel 统一按 IsExpanded 下发，界面只管照做。
    [ObservableProperty] private bool _isCompactDisplay;
    public bool HasVisibleChildren => IsGroupHeader && IsGroupExpanded && Children.Count > 0;
    public string ChevronGlyph=>IsGroupExpanded?"▾":"▸";
    partial void OnIsGroupHeaderChanged(bool value) => OnPropertyChanged(nameof(HasVisibleChildren));
    partial void OnIsGroupExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ChevronGlyph));
        OnPropertyChanged(nameof(HasVisibleChildren));
    }
    partial void OnChildrenChanged(IReadOnlyList<AdminNavigationItem> value) => OnPropertyChanged(nameof(HasVisibleChildren));
}

public sealed class AdminNavigationExpansionState
{
    private readonly Action<string, bool> _save;
    private bool _platformAffairsExpanded;
    private bool _platformFinanceExpanded;
    private bool _communityExpanded;
    private bool _shopExpanded, _productTemplateExpanded, _systemMaintenanceExpanded, _customerExpanded, _shopProductExpanded, _shopOrderExpanded, _shopFinanceExpanded, _shopCustomerExpanded, _shopPromotionExpanded;

    public AdminNavigationExpansionState(Func<string, bool, bool> load=null, Action<string, bool> save=null)
    {
        _save=save;
        _platformFinanceExpanded=load?.Invoke("AdminPlatformFinanceExpanded",true)??true;
        _communityExpanded=load?.Invoke("AdminCommunityGroupExpanded",true)??true;
        _platformAffairsExpanded=load?.Invoke("AdminPlatformAffairsExpanded",true)??true;
        _shopExpanded=load?.Invoke("AdminShopGroupExpanded",true)??true;
        _productTemplateExpanded=load?.Invoke("AdminProductTemplateGroupExpanded",true)??true;
        _systemMaintenanceExpanded=load?.Invoke("AdminSystemMaintenanceGroupExpanded",true)??true;
        _customerExpanded=load?.Invoke("AdminCustomerGroupExpanded",true)??true;
        _shopProductExpanded=load?.Invoke("AdminShopProductGroupExpanded",true)??true;
        _shopOrderExpanded=load?.Invoke("AdminShopOrderGroupExpanded",true)??true;
        _shopFinanceExpanded=load?.Invoke("AdminShopFinanceGroupExpanded",true)??true;
        _shopCustomerExpanded=load?.Invoke("AdminShopCustomerGroupExpanded",true)??true;
        _shopPromotionExpanded=load?.Invoke("AdminShopPromotionGroupExpanded",true)??true;
    }

    public bool PlatformFinanceExpanded { get=>_platformFinanceExpanded; set=>Set(ref _platformFinanceExpanded,value,"AdminPlatformFinanceExpanded"); }
    public bool ShopExpanded { get=>_shopExpanded; set=>Set(ref _shopExpanded,value,"AdminShopGroupExpanded"); }
    public bool PlatformAffairsExpanded { get=>_platformAffairsExpanded; set=>Set(ref _platformAffairsExpanded,value,"AdminPlatformAffairsExpanded"); }
    public bool ProductTemplateExpanded { get=>_productTemplateExpanded; set=>Set(ref _productTemplateExpanded,value,"AdminProductTemplateGroupExpanded"); }
    public bool SystemMaintenanceExpanded { get=>_systemMaintenanceExpanded; set=>Set(ref _systemMaintenanceExpanded,value,"AdminSystemMaintenanceGroupExpanded"); }
    public bool CustomerExpanded { get=>_customerExpanded; set=>Set(ref _customerExpanded,value,"AdminCustomerGroupExpanded"); }
    public bool CommunityExpanded { get=>_communityExpanded; set=>Set(ref _communityExpanded,value,"AdminCommunityGroupExpanded"); }
    public bool ShopProductExpanded { get=>_shopProductExpanded; set=>Set(ref _shopProductExpanded,value,"AdminShopProductGroupExpanded"); }
    public bool ShopOrderExpanded { get=>_shopOrderExpanded; set=>Set(ref _shopOrderExpanded,value,"AdminShopOrderGroupExpanded"); }
    public bool ShopFinanceExpanded { get=>_shopFinanceExpanded; set=>Set(ref _shopFinanceExpanded,value,"AdminShopFinanceGroupExpanded"); }
    public bool ShopCustomerExpanded { get=>_shopCustomerExpanded; set=>Set(ref _shopCustomerExpanded,value,"AdminShopCustomerGroupExpanded"); }
    public bool ShopPromotionExpanded { get=>_shopPromotionExpanded; set=>Set(ref _shopPromotionExpanded,value,"AdminShopPromotionGroupExpanded"); }

    private void Set(ref bool field, bool value, string key)
    {
        if(field==value)return;
        _save?.Invoke(key,value);
        field=value;
    }
}

public partial class AdminNavigationViewModel : ObservableObject
{
    private readonly AdminNavigationExpansionState _expansionState;
    public const string PlatformFinanceGroupKey = "platform-finance";
    internal const string PlatformFinanceGroupTitle = "平台财务";
    internal static bool IsPlatformFinanceSection(string key) => key?.StartsWith("platform-finance-", StringComparison.Ordinal) == true;
    private readonly AdminNavigationItem _platformFinanceGroup = new(PlatformFinanceGroupKey, PlatformFinanceGroupTitle, "财务", "");
    [ObservableProperty] private bool _isPlatformFinanceExpanded = true;
    internal void TogglePlatformFinanceGroup() { if (!IsExpanded) { ToggleSidebar(); IsPlatformFinanceExpanded = true; } else IsPlatformFinanceExpanded = !IsPlatformFinanceExpanded; }
    partial void OnIsPlatformFinanceExpandedChanged(bool value) { _expansionState.PlatformFinanceExpanded = value; UpdateItems(); }
    public const string PlatformAffairsGroupKey="shop-platform-affairs";
    private readonly AdminNavigationItem _platformAffairsGroup=new(PlatformAffairsGroupKey,"平台事务","平台","");
    [ObservableProperty] private bool _isPlatformAffairsExpanded=true;
    public const string ShopGroupKey = "shop-management";
    public const string ProductTemplateGroupKey="product-template-management";
    public const string SystemMaintenanceGroupKey="system-maintenance";
    public const string CustomerGroupKey="customer-management";
    public const string CommunityGroupKey="community-management";
    private readonly AdminNavigationItem _communityGroup=new(CommunityGroupKey,"小区管理","小区","");
    [ObservableProperty] private bool _isCommunityGroupExpanded=true;
    public const string ShopProductGroupKey="shop-product-management";
    private readonly AdminNavigationItem _shopProductGroup=new(ShopProductGroupKey,"商品管理","商品","");
    [ObservableProperty] private bool _isShopProductGroupExpanded=true;
    public const string ShopOrderGroupKey="shop-order-management";
    private readonly AdminNavigationItem _shopOrderGroup=new(ShopOrderGroupKey,"订单管理","订单","");
    [ObservableProperty] private bool _isShopOrderGroupExpanded=true;
    public const string ShopFinanceGroupKey="shop-finance-management";
    private readonly AdminNavigationItem _shopFinanceGroup=new(ShopFinanceGroupKey,"财务管理","财务","");
    [ObservableProperty] private bool _isShopFinanceGroupExpanded=true;
    public const string ShopCustomerGroupKey="shop-customer-management";
    private readonly AdminNavigationItem _shopCustomerGroup=new(ShopCustomerGroupKey,"客户管理","客户","");
    [ObservableProperty] private bool _isShopCustomerGroupExpanded=true;
    public const string ShopPromotionGroupKey="shop-promotion-management";
    private readonly AdminNavigationItem _shopPromotionGroup=new(ShopPromotionGroupKey,"促销活动","促销","");
    [ObservableProperty] private bool _isShopPromotionGroupExpanded=true;
    private readonly AdminNavigationItem _shopGroup = new(ShopGroupKey, "店铺管理", "店铺", "");
    private readonly AdminNavigationItem _shopDecorationGroup = new(ShopGroupKey, "店铺装修", "装修", "");
    private readonly AdminNavigationItem _productTemplateGroup=new(ProductTemplateGroupKey,"商品模板","模板","");
    private readonly AdminNavigationItem _systemMaintenanceGroup=new(SystemMaintenanceGroupKey,"系统维护","系统","");
    private readonly AdminNavigationItem _customerGroup=new(CustomerGroupKey,"客户管理","客户","");
    [ObservableProperty] private bool _isShopGroupExpanded = true;
    [ObservableProperty] private bool _isProductTemplateGroupExpanded=true;
    [ObservableProperty] private bool _isSystemMaintenanceGroupExpanded=true;
    [ObservableProperty] private bool _isCustomerGroupExpanded=true;
    [ObservableProperty] private IReadOnlyList<AdminNavigationItem> _menuItems=Array.Empty<AdminNavigationItem>();
    private double _viewportWidth=1200;
    private bool _desktopExpanded;
    private IReadOnlyList<AdminNavigationItem> _items=Array.Empty<AdminNavigationItem>();
    private ShopCapabilitiesDto _openingState;
    private bool _openingConfigured;
    internal void ConfigureOpeningAccess(ShopCapabilitiesDto state)
    {
        _openingConfigured=true;_openingState=state;UpdateItems();OnPropertyChanged(nameof(CanContinueOpening));
    }
    public bool CanContinueOpening=>IsShopAdmin&&_openingState is {Role:"Owner",InventoryEnabled:false,WriteMode:not 2};
    // Workspace headers belong to the shared host, including legacy menu keys without the shop- prefix.
    internal static bool IsShopWorkspaceSection(string section,bool platformMaintenance=false)=>
        !platformMaintenance&&(section is "my-shops" or "checkout"||section!="shop-categories"&&section?.StartsWith("shop-",StringComparison.Ordinal)==true);
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isNarrow;
    [ObservableProperty] private bool _isPlatformAdmin;
    [ObservableProperty] private bool _isShopAdmin;
    [ObservableProperty] private bool _isCommunityCaptain;
    [ObservableProperty] private string _searchText="";
    [ObservableProperty] private string _selectedKey="logs";
    [ObservableProperty] private IReadOnlyList<AdminNavigationItem> _visibleItems=Array.Empty<AdminNavigationItem>();
    [ObservableProperty] private bool _isPlatformFinance;
    public bool IsAuthorized=>IsPlatformAdmin||IsPlatformFinance||IsShopAdmin||IsCommunityCaptain;
    public string RoleDescription=>IsPlatformFinance ? "平台维护" : IsCommunityCaptain?"小区维护":"店铺经营配置";
    public string CurrentTitle=>_items.FirstOrDefault(x=>x.Key==SelectedKey)?.Title ?? "维护";
    public bool ShowCheckout=>IsAuthorized&&SelectedKey=="checkout";
    public bool ShowProductAttributes=>IsAuthorized&&SelectedKey == "product-attributes";
    public bool ShowCombinations=>IsAuthorized&&SelectedKey is "combinations" or "shop-combinations";
    public bool ShowShopSection=>IsShopAdmin&&(SelectedKey is "shop-orders" or "shop-returns" or "shop-customers" or "shop-customer-roles" or "shop-coupons" or "shop-full-reductions" or "shop-limited-discounts" or "shop-product-reviews" or "shop-product-categories" or "shop-product-tags" or "shop-product-brands"
        ||_items.Any(item=>item.Key==SelectedKey&&item.Group is "财务管理" or "促销活动"));
    public bool ShowAccessDenied=>!IsAuthorized;
    public bool SidebarVisible=>IsAuthorized&&(!IsNarrow||IsExpanded);
    public bool ScrimVisible=>IsAuthorized&&IsNarrow&&IsExpanded;
    public double SidebarWidth=>IsNarrow ? Math.Min(280,Math.Max(0,_viewportWidth-24)) : IsExpanded ? 240 : 64;
    public GridLength SidebarColumnWidth=>new(IsAuthorized&&!IsNarrow ? SidebarWidth : 0);
    public int SidebarColumnSpan=>IsNarrow?2:1;
    public string ToggleDescription=>IsExpanded?"收起维护导航":"展开维护导航";
    public string ToggleText=>IsExpanded?"收起导航":"展开导航";
    public AdminNavigationViewModel(bool expanded=true, AdminNavigationExpansionState expansionState=null)
    {
        _expansionState=expansionState??new();
        _isPlatformAffairsExpanded=_expansionState.PlatformAffairsExpanded;
        _isPlatformFinanceExpanded=_expansionState.PlatformFinanceExpanded;
        _desktopExpanded=expanded;_isExpanded=expanded;
        _isShopGroupExpanded=_expansionState.ShopExpanded;
        _isProductTemplateGroupExpanded=_expansionState.ProductTemplateExpanded;
        _isSystemMaintenanceGroupExpanded=_expansionState.SystemMaintenanceExpanded;
        _isCustomerGroupExpanded=_expansionState.CustomerExpanded;
        _isCommunityGroupExpanded=_expansionState.CommunityExpanded;
        _isShopProductGroupExpanded=_expansionState.ShopProductExpanded;
        _isShopOrderGroupExpanded=_expansionState.ShopOrderExpanded;
        _isShopFinanceGroupExpanded=_expansionState.ShopFinanceExpanded;
        _isShopCustomerGroupExpanded=_expansionState.ShopCustomerExpanded;
        _isShopPromotionGroupExpanded=_expansionState.ShopPromotionExpanded;
    }
    // Cached pages restore the latest choices made in another page's sidebar.
    public void RestoreGroupExpansion()
    {
        IsPlatformAffairsExpanded=_expansionState.PlatformAffairsExpanded;
        IsPlatformFinanceExpanded=_expansionState.PlatformFinanceExpanded;
        IsShopGroupExpanded=_expansionState.ShopExpanded;
        IsProductTemplateGroupExpanded=_expansionState.ProductTemplateExpanded;
        IsSystemMaintenanceGroupExpanded=_expansionState.SystemMaintenanceExpanded;
        IsCustomerGroupExpanded=_expansionState.CustomerExpanded;
        IsCommunityGroupExpanded=_expansionState.CommunityExpanded;
        IsShopProductGroupExpanded=_expansionState.ShopProductExpanded;
        IsShopOrderGroupExpanded=_expansionState.ShopOrderExpanded;
        IsShopFinanceGroupExpanded=_expansionState.ShopFinanceExpanded;
        IsShopCustomerGroupExpanded=_expansionState.ShopCustomerExpanded;
        IsShopPromotionGroupExpanded=_expansionState.ShopPromotionExpanded;
    }
    public void ConfigureAccess(bool platform,bool shop,bool staffOnly=false,bool captain=false,bool finance=false)
    {
        IsPlatformAdmin=platform;IsShopAdmin=shop;IsCommunityCaptain=captain;IsPlatformFinance=platform||finance;
        List<AdminNavigationItem> items=[];
        if(shop)items.Add(new("shop-home","经营首页","首页",""));
        if(platform)
        {
            items.Add(new("applications","店铺列表","列表","店铺管理","PlatformShopList"));
            items.Add(new("shop-categories","店铺分类","分类","店铺管理","PlatformShopCategory"));
            items.Add(new("template-products","商品列表","商品","商品模板","PlatformProductList"));
            items.Add(new("template-categories","商品分类","分类","商品模板","PlatformProductCategory"));
            items.Add(new("template-tags","商品标签","标签","商品模板","PlatformProductTag"));
            items.Add(new("template-brands","商品品牌","品牌","商品模板","PlatformProductBrand"));
            items.Add(new("customers","客户列表","列表","客户管理","PlatformCustomerList"));
            items.Add(new("customer-roles","客户角色","角色","客户管理","PlatformCustomerRole"));
            items.Add(new("activities","平台活动","活动","系统维护","PlatformActivityList"));
            items.Add(new("logs","日志查看","日志","系统维护","PlatformLogList"));
            items.Add(new("registration","新建店铺 / 初始化状态","开店","店铺管理","ShopRegistration"));
            items.Add(new("agreement","平台开店协议","协议","店铺管理","ShopAgreementAdmin"));
            items.Add(new("currencies","币种与汇率","货币","系统维护","CurrencySettings?platform=true"));
            items.Add(new("message-settings","私信设置","私信","系统维护","MessageSettings"));
            items.Add(new("festival-calendar","节日日历与街图创作","节日","系统维护","FestivalCalendar"));
            items.Add(new("financial-advisors","财务顾问登记","顾问","系统维护","FinancialAdvisorDirectory"));
            items.Add(new("community-expenses","小区财务","财务","小区管理","CommunityExpenses"));
            items.Add(new("community-districts","小区列表","列表","小区管理","CommunityCaptainWorkspace?section=辖区与任命&mode=list"));
            items.Add(new("community-create","增加小区","增加","小区管理","CommunityCaptainWorkspace?section=辖区与任命&mode=create"));
            items.Add(new("community-captains","团长任命","任命","小区管理","CommunityCaptainWorkspace?section=辖区与任命&mode=appointments"));
            items.Add(new("community-composition","店铺归属","店铺","小区管理","CommunityCaptainWorkspace?section=辖区与任命&mode=shops"));
            items.Add(new("ledger-recognition-rules","账单识别规则","识别","系统维护","LedgerRecognitionRules"));
        }
        if (IsPlatformFinance)
        {
            AddFinance("workbench", "财务工作台", "总览");
            AddFinance("books", "建账与期初", "期初");
            AddFinance("journal", "记账凭证", "凭证");
            AddFinance("ledger", "账簿与试算", "账簿");
            AddFinance("statements", "会计报表", "报表");
            AddFinance("settlement-cycle", "结算周期报告", "结算");
            AddFinance("investor-package", "投资人资料包", "资料");
            AddFinance("billing", "收费与出账", "出账");
            AddFinance("receipts", "收款与核销", "收款");
            AddFinance("expenses", "支出与责任中心", "支出");
            AddFinance("reconciliation", "对账与凭证", "对账");
            AddFinance("close", "月结与账本", "月结");
            AddFinance("ledger-period", "总账关账与归档", "关账");
        }
        void AddFinance(string section, string title, string compact) =>
            items.Add(new($"platform-finance-{section}", title, compact, PlatformFinanceGroupTitle, $"PlatformExpenses?financeSection={section}"));
        if(shop&&!staffOnly)
        {
            items.Add(new("shop-opening-management","开店与期初管理","期初","店铺管理","ShopOpeningManagement"));
            items.Add(new("shop-backups","备份与数据恢复","备份","店铺管理","ShopBackups"));
            items.Add(new("shop-financial-services","财务顾问","顾问","店铺管理","ShopFinancialServices?section=shop-financial-services"));
            items.Add(new("shop-governance-committee","商家议事会","议事","平台事务","GovernanceCommittee"));
            items.Add(new("shop-platform-ledger","平台公开月度账本","账本","平台事务","GovernanceLedger"));
            items.Add(new("shop-currency","货币设定","货币","店铺管理","CurrencySettings"));
            items.Add(new("shop-business-hours","店铺作息","作息","店铺管理","ShopBusinessHours"));
            items.Add(new("shop-location","店铺位置","位置","店铺管理","ShopLocation"));
            items.Add(new("my-shops","我的店铺与商品","本店","店铺管理","ShopWorkspace?manage=true"));
            if (!platform)
                items.Add(new("shop-payment-qrs","商户收款码","收款码","店铺管理","ShopPaymentQr?section=shop-payment-qrs"));
            items.Add(new("shop-products","商品列表","商品","商品管理","ShopWorkspace?manage=true&section=shop-products"));
            items.Add(new("shop-product-categories","商品分类","分类","商品管理","ShopProductMetadata?kind=categories"));
            items.Add(new("shop-product-tags","商品标签","标签","商品管理","ShopProductMetadata?kind=tags"));
            items.Add(new("shop-product-brands","商品品牌","品牌","商品管理","ShopProductMetadata?kind=brands"));
            items.Add(new("shop-bundles","商品组合","套餐","商品管理","ShopBundles"));
            items.Add(new("shop-suppliers","供货商","供货","商品管理","ShopSuppliers"));
            items.Add(new("shop-product-attributes","商品属性","属性","商品管理","ShopAttributeDefinitions"));
            items.Add(new("shop-combinations","属性组合","组合","商品管理"));
            items.Add(new("shop-orders","订单列表","订单","订单管理","ShopOperationsWorkspace?section=shop-orders"));
            items.Add(new("shop-returns","退货管理","退货","订单管理","ShopOperationsWorkspace?section=shop-returns"));
            items.Add(new("shop-finance-inventory","进销存","进销","财务管理","ShopOperationsWorkspace?section=shop-finance-inventory"));
            items.Add(new("shop-finance-assets","资产管理","资产","财务管理"));
            items.Add(new("shop-service-costs","后台费用","费用","财务管理","ShopServiceCosts"));
            items.Add(new("shop-finance-compliance","内控合规","合规","财务管理"));
            items.Add(new("shop-customers","客户列表","列表","店铺客户管理"));
            items.Add(new("shop-customer-roles","客户角色","角色","店铺客户管理"));
            items.Add(new("shop-coupons","优惠券管理","券码","促销活动","ShopCoupons"));
            items.Add(new("shop-promotion-bundles","组 · 组合优惠","组","促销活动","ShopBundles?section=shop-promotion-bundles"));
            items.Add(new("shop-full-reductions","满减活动","满减","促销活动","ShopPromotions?section=shop-full-reductions"));
            items.Add(new("shop-limited-discounts","限时折扣","限折","促销活动","ShopPromotions?section=shop-limited-discounts"));
            items.Add(new("shop-direct-discounts","直降活动","直降","促销活动","ShopPromotions?section=shop-direct-discounts"));
            items.Add(new("shop-free-offers","免单活动","免单","促销活动","ShopPromotions?section=shop-free-offers"));
            items.Add(new("shop-offer-previews","活动预告","预告","促销活动","ShopPromotions?section=shop-offer-previews"));
            items.Add(new("shop-trials","尝 · 试用活动","尝","促销活动","ShopPromotions?section=shop-trials"));
            items.Add(new("shop-lotteries","奖 · 购买抽奖","奖","促销活动","ShopPromotions?section=shop-lotteries"));
            items.Add(new("shop-product-reviews","商品评价","评价","促销活动","ShopProductReviews?manage=true"));
        }
        if(shop)
        {
            if (OperatingSystem.IsWindows() || OperatingSystem.IsAndroid())
                items.Add(new("shop-pos","门店 POS","收银","订单管理","ShopPos?section=shop-pos"));
            items.Add(new("shop-finance-cashflow","资金流","资金","财务管理","ShopFinanceCashflow?section=shop-finance-cashflow"));
            items.Add(new("shop-finance-analysis","经营分析","经营","财务管理","ShopFinanceAnalysis?section=shop-finance-analysis"));
            items.Add(new("shop-finance-accounting","财务核算","核算","财务管理","ShopFinanceAccounting?section=shop-finance-accounting"));
            items.Add(new("shop-finance-vouchers","会计凭证","凭证","财务管理","ShopFinanceVouchers?section=shop-finance-vouchers"));
            items.Add(new("shop-finance-reports","核算报表","报表","财务管理","ShopFinanceReports?section=shop-finance-reports"));
            items.Add(new("shop-finance-close","月结","月结","财务管理","ShopFinancePeriodClose?section=shop-finance-close"));
            items.Add(new("shop-purchases","采购管理","采购","财务管理","ShopPurchasingWorkspace?section=shop-purchases"));
            items.Add(new("shop-payables","暂估应付","应付","财务管理","ShopPurchasingWorkspace?section=shop-payables"));
            items.Add(new("shop-inventory-reports","库存报表","报表","财务管理","ShopPurchasingWorkspace?section=shop-inventory-reports"));
        }
        if(captain&&!platform)
        {
            items.Add(new("community-expenses","小区财务","财务","小区维护","CommunityExpenses"));
            foreach(var (key,title,compact) in new[]{("dashboard","工作台","待办"),("shops","辖区店铺","店铺"),("customers","辖区客户","客户"),
                ("work","事务服务","事务"),("complaints","投诉整改","投诉"),("decisions","会议与处置","处置"),
                ("notices","通知活动","通知"),("reports","履职交接","履职"),("office","办公地点","办公")})
                items.Add(new("community-"+key,title,compact,"小区维护","CommunityCaptainWorkspace?section="+Uri.EscapeDataString(title)));
        }
        if (platform || shop || captain)
            items.Add(new("help-center", "帮助中心", "帮助", shop ? "财务管理" : platform?"系统维护":"小区维护", Views.Help.HelpCenterPage.Route));
        if((platform||shop)&&!staffOnly)
        {
            items.Add(new("checkout","结算属性","结算","店铺管理"));
        }
        if(platform)
        {
            items.Add(new("product-attributes","商品属性","属性","商品模板"));
            items.Add(new("combinations","属性组合","组合","商品模板"));
        }
        _items=items;
        if(!_items.Any(x=>x.Key==SelectedKey))SelectedKey=platform?"logs":captain?"community-dashboard":shop?"shop-home":"";
        UpdateItems();NotifyLayout();NotifySelection();OnPropertyChanged(nameof(CanContinueOpening));
    }
    public AdminNavigationItem Select(string key)
    {
        var item=_items.FirstOrDefault(x=>x.Key==key);
        if(item is null)return null;
        if(item.Route is null)SelectedKey=key;
        if(IsNarrow)IsExpanded=false;
        return item;
    }
    public void ToggleShopGroup() => IsShopGroupExpanded = !IsShopGroupExpanded;
    partial void OnIsShopGroupExpandedChanged(bool value) { _expansionState.ShopExpanded=value;UpdateItems(); }
    public void ToggleProductTemplateGroup()=>IsProductTemplateGroupExpanded=!IsProductTemplateGroupExpanded;
    partial void OnIsProductTemplateGroupExpandedChanged(bool value) { _expansionState.ProductTemplateExpanded=value;UpdateItems(); }
    public void ToggleSystemMaintenanceGroup()=>IsSystemMaintenanceGroupExpanded=!IsSystemMaintenanceGroupExpanded;
    partial void OnIsSystemMaintenanceGroupExpandedChanged(bool value) { _expansionState.SystemMaintenanceExpanded=value;UpdateItems(); }
    public void ToggleCustomerGroup()=>IsCustomerGroupExpanded=!IsCustomerGroupExpanded;
    public void ToggleCommunityGroup()=>IsCommunityGroupExpanded=!IsCommunityGroupExpanded;
    partial void OnIsCommunityGroupExpandedChanged(bool value) { _expansionState.CommunityExpanded=value;UpdateItems(); }
    partial void OnIsCustomerGroupExpandedChanged(bool value) { _expansionState.CustomerExpanded=value;UpdateItems(); }
    public void ToggleShopProductGroup()=>IsShopProductGroupExpanded=!IsShopProductGroupExpanded;
    partial void OnIsShopProductGroupExpandedChanged(bool value) { _expansionState.ShopProductExpanded=value;UpdateItems(); }
    public void ToggleShopOrderGroup()=>IsShopOrderGroupExpanded=!IsShopOrderGroupExpanded;
    partial void OnIsShopOrderGroupExpandedChanged(bool value) { _expansionState.ShopOrderExpanded=value;UpdateItems(); }
    public void ToggleShopFinanceGroup()=>IsShopFinanceGroupExpanded=!IsShopFinanceGroupExpanded;
    partial void OnIsShopFinanceGroupExpandedChanged(bool value) { _expansionState.ShopFinanceExpanded=value;UpdateItems(); }
    public void ToggleShopCustomerGroup()=>IsShopCustomerGroupExpanded=!IsShopCustomerGroupExpanded;
    partial void OnIsShopCustomerGroupExpandedChanged(bool value) { _expansionState.ShopCustomerExpanded=value;UpdateItems(); }
    public void ToggleShopPromotionGroup()=>IsShopPromotionGroupExpanded=!IsShopPromotionGroupExpanded;
    public void TogglePlatformAffairsGroup()=>IsPlatformAffairsExpanded=!IsPlatformAffairsExpanded;
    partial void OnIsPlatformAffairsExpandedChanged(bool value) { _expansionState.PlatformAffairsExpanded=value;UpdateItems(); }
    partial void OnIsShopPromotionGroupExpandedChanged(bool value) { _expansionState.ShopPromotionExpanded=value;UpdateItems(); }
    public void ToggleSidebar(){IsExpanded=!IsExpanded;if(!IsNarrow)_desktopExpanded=IsExpanded;}
    public void CloseOverlay(){if(IsNarrow)IsExpanded=false;}
    public void RestoreExpanded(bool expanded)
    {
        _desktopExpanded = expanded;
        IsExpanded = !IsNarrow && expanded;
    }
    public bool SetCurrentSection(string key, bool revealGroup=true)
    {
        if (!_items.Any(item => item.Key == key)) return false;
        if (revealGroup && IsPlatformFinanceSection(key)) IsPlatformFinanceExpanded = true;
        if (revealGroup && _items.Any(item => item.Key == key && item.Group == "店铺管理"))
            IsShopGroupExpanded = true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="商品模板"))IsProductTemplateGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="系统维护"))IsSystemMaintenanceGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="客户管理"))IsCustomerGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="小区管理"))IsCommunityGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="商品管理"))IsShopProductGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="订单管理"))IsShopOrderGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="财务管理"))IsShopFinanceGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="店铺客户管理"))IsShopCustomerGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="促销活动"))IsShopPromotionGroupExpanded=true;
        if(revealGroup&&_items.Any(item=>item.Key==key&&item.Group=="平台事务"))IsPlatformAffairsExpanded=true;
        SelectedKey = key;
        return true;
    }
    public void SetViewport(double width)
    {
        if(!double.IsFinite(width)||width<=0)return;
        _viewportWidth=width;var narrow=width<900;
        if(narrow!=IsNarrow){IsNarrow=narrow;IsExpanded=narrow?false:_desktopExpanded;}
        NotifyLayout();
    }
    partial void OnIsExpandedChanged(bool value){UpdateItems();NotifyLayout();}
    partial void OnSearchTextChanged(string value)=>UpdateItems();
    partial void OnSelectedKeyChanged(string value){UpdateItems();NotifySelection();}
    private void UpdateItems()
    {
        var query=IsExpanded?SearchText?.Trim()??"":"";
        var shopGroup=IsPlatformAdmin?_shopGroup:_shopDecorationGroup;
        var items=_items.Where(x=>query.Length==0||x.Title.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Group.Contains(query,StringComparison.OrdinalIgnoreCase)
            ||x.Group=="店铺管理"&&shopGroup.Title.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();

        foreach(var item in items)
        {
            item.IsOpeningRestricted=_openingConfigured&&ShopOpeningAccess.Menu(item.Key,_openingState).Restricted;
            item.IsSelected=item.Key==SelectedKey;
            item.DisplayTitle=(item.IsOpeningRestricted?"🔒 ":"")+(IsExpanded?item.Title:item.CompactTitle);
            item.IsGroupHeader=false;
            item.IsCompactDisplay=!IsExpanded;
        }
        VisibleItems=items;
        var shops=items.Where(item=>item.Group=="店铺管理").ToArray();
        var menu=new List<AdminNavigationItem>();
        menu.AddRange(items.Where(item=>item.Key=="shop-home"));
        var platformFinance = items.Where(item => item.Group == PlatformFinanceGroupTitle).ToArray();
        if (platformFinance.Length > 0)
        {
            _platformFinanceGroup.IsGroupHeader = true;
            _platformFinanceGroup.IsGroupExpanded = IsPlatformFinanceExpanded && IsExpanded;
            _platformFinanceGroup.IsCompactDisplay = !IsExpanded;
            _platformFinanceGroup.DisplayTitle = IsExpanded ? _platformFinanceGroup.Title : _platformFinanceGroup.CompactTitle;
            SetChildren(_platformFinanceGroup, platformFinance);
            _platformFinanceGroup.HasActiveChild = IsPlatformFinanceSection(SelectedKey);
            menu.Add(_platformFinanceGroup);
        }
        if(shops.Length>0)
        {
            // Search reveals matching children even when their accordion was closed.
            var accordionOpen=IsShopGroupExpanded||query.Length>0;
            // 展开箭头改由 ChevronGlyph 单独绑定，标题文字不再掺入图形符号。
            shopGroup.DisplayTitle=IsExpanded ? shopGroup.Title : shopGroup.CompactTitle;
            // 折叠只隐藏子树，保留当前 WinUI 导航元素。
            shopGroup.IsGroupHeader=IsExpanded;
            shopGroup.IsCompactDisplay=!IsExpanded;
            shopGroup.IsGroupExpanded=accordionOpen;
            SetChildren(shopGroup, shops);
            // 母项自己不指向任何页面，所以 IsSelected 恒为 false；
            // 「子树里有当前页」由 HasActiveChild 表达，判断仍基于全部项，
            // 这样即便搜索把子项过滤掉了，母项照样能提示命中。
            shopGroup.IsSelected=false;
            shopGroup.HasActiveChild=_items.Any(item=>item.Group=="店铺管理"&&item.Key==SelectedKey);
            menu.Add(shopGroup);
        }
        var templates=items.Where(item=>item.Group=="商品模板").ToArray();
        if(templates.Length>0)
        {
            var open=IsProductTemplateGroupExpanded||query.Length>0;
            _productTemplateGroup.DisplayTitle=IsExpanded?"商品模板":"模板";
            _productTemplateGroup.IsGroupHeader=IsExpanded;
            _productTemplateGroup.IsCompactDisplay=!IsExpanded;
            _productTemplateGroup.IsGroupExpanded=open;
            SetChildren(_productTemplateGroup, templates);
            _productTemplateGroup.IsSelected=false;
            _productTemplateGroup.HasActiveChild=_items.Any(item=>item.Group=="商品模板"&&item.Key==SelectedKey);
            menu.Add(_productTemplateGroup);
        }
        var maintenance=items.Where(item=>item.Group=="系统维护").ToArray();
        if(maintenance.Length>0)
        {
            var open=IsSystemMaintenanceGroupExpanded||query.Length>0;
            _systemMaintenanceGroup.DisplayTitle=IsExpanded?"系统维护":"系统";
            _systemMaintenanceGroup.IsGroupHeader=IsExpanded;
            _systemMaintenanceGroup.IsCompactDisplay=!IsExpanded;
            _systemMaintenanceGroup.IsGroupExpanded=open;
            SetChildren(_systemMaintenanceGroup, maintenance);
            _systemMaintenanceGroup.IsSelected=false;
            _systemMaintenanceGroup.HasActiveChild=_items.Any(item=>item.Group=="系统维护"&&item.Key==SelectedKey);
            menu.Add(_systemMaintenanceGroup);
        }
        var communities=items.Where(item=>item.Group=="小区管理").ToArray();
        if(communities.Length>0)
        {
            _communityGroup.DisplayTitle=IsExpanded?"小区管理":"小区";
            _communityGroup.IsGroupHeader=IsExpanded;_communityGroup.IsCompactDisplay=!IsExpanded;
            _communityGroup.IsGroupExpanded=IsCommunityGroupExpanded||query.Length>0;
            SetChildren(_communityGroup,communities);_communityGroup.IsSelected=false;
            _communityGroup.HasActiveChild=_items.Any(item=>item.Group=="小区管理"&&item.Key==SelectedKey);
            menu.Add(_communityGroup);
        }
        var customers=items.Where(item=>item.Group=="客户管理").ToArray();
        if(customers.Length>0)
        {
            var open=IsCustomerGroupExpanded||query.Length>0;
            _customerGroup.DisplayTitle=IsExpanded?"客户管理":"客户";
            _customerGroup.IsGroupHeader=IsExpanded;
            _customerGroup.IsCompactDisplay=!IsExpanded;
            _customerGroup.IsGroupExpanded=open;
            SetChildren(_customerGroup, customers);
            _customerGroup.IsSelected=false;
            _customerGroup.HasActiveChild=_items.Any(item=>item.Group=="客户管理"&&item.Key==SelectedKey);
            menu.Add(_customerGroup);
        }
        var products=items.Where(item=>item.Group=="商品管理").ToArray();
        if(products.Length>0)
        {
            var open=IsShopProductGroupExpanded||query.Length>0;
            _shopProductGroup.DisplayTitle=IsExpanded?"商品管理":"商品";
            _shopProductGroup.IsGroupHeader=IsExpanded;
            _shopProductGroup.IsGroupExpanded=open;
            _shopProductGroup.IsCompactDisplay=!IsExpanded;
            SetChildren(_shopProductGroup, products);
            _shopProductGroup.IsSelected=false;
            _shopProductGroup.HasActiveChild=_items.Any(item=>item.Group=="商品管理"&&item.Key==SelectedKey);
            menu.Add(_shopProductGroup);
        }
        var orders=items.Where(item=>item.Group=="订单管理").ToArray();
        if(orders.Length>0)
        {
            var open=IsShopOrderGroupExpanded||query.Length>0;
            _shopOrderGroup.DisplayTitle=IsExpanded?"订单管理":"订单";
            _shopOrderGroup.IsGroupHeader=IsExpanded;
            _shopOrderGroup.IsGroupExpanded=open;
            _shopOrderGroup.IsCompactDisplay=!IsExpanded;
            SetChildren(_shopOrderGroup, orders);
            _shopOrderGroup.IsSelected=false;
            _shopOrderGroup.HasActiveChild=_items.Any(item=>item.Group=="订单管理"&&item.Key==SelectedKey);
            menu.Add(_shopOrderGroup);
        }
        var finance=items.Where(item=>item.Group=="财务管理").ToArray();
        if(finance.Length>0)
        {
            var open=IsShopFinanceGroupExpanded||query.Length>0;
            _shopFinanceGroup.DisplayTitle=IsExpanded?"财务管理":"财务";
            _shopFinanceGroup.IsGroupHeader=IsExpanded;
            _shopFinanceGroup.IsGroupExpanded=open;
            _shopFinanceGroup.IsCompactDisplay=!IsExpanded;
            SetChildren(_shopFinanceGroup, finance);
            _shopFinanceGroup.IsSelected=false;
            _shopFinanceGroup.HasActiveChild=_items.Any(item=>item.Group=="财务管理"&&item.Key==SelectedKey);
            menu.Add(_shopFinanceGroup);
        }
        var shopCustomers=items.Where(item=>item.Group=="店铺客户管理").ToArray();
        if(shopCustomers.Length>0)
        {
            var open=IsShopCustomerGroupExpanded||query.Length>0;
            _shopCustomerGroup.DisplayTitle=IsExpanded?"客户管理":"客户";
            _shopCustomerGroup.IsGroupHeader=IsExpanded;
            _shopCustomerGroup.IsGroupExpanded=open;
            _shopCustomerGroup.IsCompactDisplay=!IsExpanded;
            SetChildren(_shopCustomerGroup, shopCustomers);
            _shopCustomerGroup.IsSelected=false;
            _shopCustomerGroup.HasActiveChild=_items.Any(item=>item.Group=="店铺客户管理"&&item.Key==SelectedKey);
            menu.Add(_shopCustomerGroup);
        }
        var promotions=items.Where(item=>item.Group=="促销活动").ToArray();
        if(promotions.Length>0)
        {
            var open=IsShopPromotionGroupExpanded||query.Length>0;
            _shopPromotionGroup.DisplayTitle=IsExpanded?"促销活动":"促销";
            _shopPromotionGroup.IsGroupHeader=IsExpanded;
            _shopPromotionGroup.IsGroupExpanded=open;
            _shopPromotionGroup.IsCompactDisplay=!IsExpanded;
            SetChildren(_shopPromotionGroup, promotions);
            _shopPromotionGroup.IsSelected=false;
            _shopPromotionGroup.HasActiveChild=_items.Any(item=>item.Group=="促销活动"&&item.Key==SelectedKey);
            menu.Add(_shopPromotionGroup);
        }
        var affairs=items.Where(item=>item.Group=="平台事务").ToArray();
        if(affairs.Length>0)
        {
            _platformAffairsGroup.DisplayTitle=IsExpanded?"平台事务":"平台";
            _platformAffairsGroup.IsGroupHeader=IsExpanded;
            _platformAffairsGroup.IsGroupExpanded=IsPlatformAffairsExpanded||query.Length>0;
            _platformAffairsGroup.IsCompactDisplay=!IsExpanded;
            SetChildren(_platformAffairsGroup,affairs);
            _platformAffairsGroup.IsSelected=false;
            _platformAffairsGroup.HasActiveChild=_items.Any(item=>item.Group=="平台事务"&&item.Key==SelectedKey);
            menu.Add(_platformAffairsGroup);
        }
        menu.AddRange(items.Where(item=>item.Key != "shop-home" && item.Group != PlatformFinanceGroupTitle &&
            item.Group!="店铺管理"&&item.Group!="商品模板"&&item.Group!="系统维护"&&item.Group!="客户管理"&&item.Group!="小区管理"&&item.Group!="商品管理"&&item.Group!="订单管理"&&item.Group!="财务管理"&&item.Group!="店铺客户管理"&&item.Group!="促销活动"&&item.Group!="平台事务"));
        // Do not replace the layout containing the button that is handling Clicked.
        if (!MenuItems.SequenceEqual(menu))
            MenuItems = menu;
    }
    private static void SetChildren(AdminNavigationItem group, IReadOnlyList<AdminNavigationItem> children)
    {
        if (!group.Children.SequenceEqual(children))
            group.Children = children;
    }

    private void NotifySelection()
    {
        foreach(var name in new[]{nameof(CurrentTitle),nameof(ShowCheckout),nameof(ShowProductAttributes),nameof(ShowCombinations),nameof(ShowShopSection)})OnPropertyChanged(name);
    }
    private void NotifyLayout()
    {
        foreach(var name in new[]{nameof(IsAuthorized),nameof(RoleDescription),nameof(ShowAccessDenied),nameof(SidebarVisible),nameof(ScrimVisible),nameof(SidebarWidth),nameof(SidebarColumnWidth),nameof(SidebarColumnSpan),nameof(ToggleText),nameof(ToggleDescription)})OnPropertyChanged(name);
    }
}
