namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class AdminNavigationViewModelTests
{
    [TestMethod]
    public void FinanceEntriesFollowMaintenanceRole()
    {
        var menu = new AdminNavigationViewModel();
        menu.ConfigureAccess(platform: true, shop: false);
        var finance = menu.MenuItems.Single(item => item.Key == AdminNavigationViewModel.PlatformFinanceGroupKey);
        Assert.AreSame(finance, menu.MenuItems.First());
        Assert.IsTrue(finance.IsGroupHeader);
        CollectionAssert.AreEqual(new[] { "workbench", "books", "journal", "ledger", "statements", "settlement-cycle", "investor-package",
                "billing", "receipts", "expenses", "reconciliation", "close", "ledger-period" },
            finance.Children.Select(item => item.Key["platform-finance-".Length..]).ToArray());
        if (menu.IsSystemMaintenanceGroupExpanded) menu.ToggleSystemMaintenanceGroup();
        Assert.AreEqual("PlatformExpenses?financeSection=receipts", menu.Select("platform-finance-receipts")?.Route);
        Assert.IsTrue(menu.SetCurrentSection("platform-finance-receipts"));
        Assert.IsTrue(finance.HasActiveChild);
        Assert.IsTrue(finance.Children.Single(item => item.Key == "platform-finance-receipts").IsSelected);
        menu.TogglePlatformFinanceGroup();
        Assert.IsFalse(finance.HasVisibleChildren);
        Assert.IsTrue(finance.HasActiveChild);
        Assert.IsFalse(menu.IsSystemMaintenanceGroupExpanded);
        Assert.AreEqual("CommunityExpenses", menu.Select("community-expenses")?.Route);

        menu.ConfigureAccess(platform: false, shop: false, finance: true);
        Assert.IsTrue(menu.IsAuthorized);
        Assert.AreEqual("PlatformExpenses?financeSection=books", menu.Select("platform-finance-books")?.Route);
        Assert.AreEqual("PlatformExpenses?financeSection=investor-package", menu.Select("platform-finance-investor-package")?.Route);
        Assert.IsNull(menu.Select("community-expenses"));
        Assert.IsNull(menu.Select("applications"));

        menu.ConfigureAccess(platform: false, shop: false, captain: true);
        Assert.IsNull(menu.Select("platform-finance-workbench"));
        Assert.IsNull(menu.Select("platform-finance-investor-package"));
        Assert.AreEqual("CommunityExpenses", menu.Select("community-expenses")?.Route);

        menu.ConfigureAccess(platform: false, shop: true);
        Assert.IsNull(menu.Select("platform-finance-workbench"));
        Assert.IsNull(menu.Select("community-expenses"));
    }

    [TestMethod]
    public void OperationsStartsAtHomeAndRetainsLegacyEditors()
    {
        var vm=new AdminNavigationViewModel();
        vm.ConfigureAccess(false,true);
        Assert.AreEqual("shop-home",vm.SelectedKey);
        Assert.AreEqual("shop-home",vm.MenuItems.First().Key);
        Assert.AreEqual(1,vm.MenuItems.Count(item=>item.Key=="shop-home"));
        Assert.IsNotNull(vm.Select("checkout"));
        vm.ConfigureAccess(false,false);
        Assert.IsNull(vm.Select("shop-home"));
    }
    [TestMethod]
    public void PlatformAffairsKeepsBothPagesUnderOneGroupAndRestoresSelection()
    {
        var state=new AdminNavigationExpansionState();
        var vm=new AdminNavigationViewModel(expansionState:state);vm.ConfigureAccess(false,true);
        var group=vm.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.PlatformAffairsGroupKey);
        CollectionAssert.AreEqual(new[]{"shop-governance-committee","shop-platform-ledger"},group.Children.Select(x=>x.Key).ToArray());
        Assert.IsFalse(vm.MenuItems.Any(x=>x.Key is "shop-governance-committee" or "shop-platform-ledger"));
        vm.TogglePlatformAffairsGroup();Assert.IsFalse(group.IsGroupExpanded);
        vm.SetCurrentSection("shop-platform-ledger");Assert.IsTrue(group.IsGroupExpanded);Assert.IsTrue(group.HasActiveChild);
        vm.TogglePlatformAffairsGroup();
        var next=new AdminNavigationViewModel(expansionState:state);next.ConfigureAccess(false,true);Assert.IsFalse(next.IsPlatformAffairsExpanded);
        next.SearchText="议事";
        Assert.IsTrue(next.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.PlatformAffairsGroupKey).IsGroupExpanded);
        next.ConfigureAccess(false,false);Assert.IsFalse(next.MenuItems.Any(x=>x.Key==AdminNavigationViewModel.PlatformAffairsGroupKey));
    }
    [TestMethod]
    public void ShopTopLevelMenusRespectPermissionsAndSupportSearchAndSelection()
    {
        var vm = new AdminNavigationViewModel();
        vm.ConfigureAccess(false, true);
        var keys = new[] { AdminNavigationViewModel.ShopProductGroupKey, AdminNavigationViewModel.ShopOrderGroupKey, AdminNavigationViewModel.ShopFinanceGroupKey, AdminNavigationViewModel.ShopCustomerGroupKey, AdminNavigationViewModel.ShopPromotionGroupKey };
        CollectionAssert.AreEqual(keys, vm.MenuItems.Where(x => keys.Contains(x.Key)).Select(x => x.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "商品管理", "订单管理", "财务管理", "客户管理", "促销活动" },
            vm.MenuItems.Where(x => keys.Contains(x.Key)).Select(x => x.Title).ToArray());
        Assert.AreEqual("ShopWorkspace?manage=true&section=shop-products", vm.Select("shop-products")?.Route);
        Assert.AreEqual("ShopCoupons", vm.Select("shop-coupons")?.Route);
        Assert.AreEqual("ShopBundles", vm.Select("shop-bundles")?.Route);
        Assert.AreEqual("ShopAttributeDefinitions", vm.Select("shop-product-attributes")?.Route);
        foreach (var key in new[] { "shop-coupons", "shop-full-reductions", "shop-limited-discounts", "shop-product-reviews" })
        {
            vm.Select(key);
            vm.SetCurrentSection(key);
            Assert.IsTrue(vm.ShowShopSection);
            Assert.IsTrue(vm.VisibleItems.Single(x => x.Key == key).IsSelected);
            Assert.IsFalse(vm.ShowCheckout);
        }
        Assert.AreEqual("商品评价", vm.CurrentTitle);
        vm.SearchText = "财务";
        CollectionAssert.AreEquivalent(new[]{AdminNavigationViewModel.ShopGroupKey,AdminNavigationViewModel.ShopFinanceGroupKey},
            vm.MenuItems.Select(x=>x.Key).ToArray());
        Assert.AreEqual("shop-financial-services",vm.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.ShopGroupKey).Children.Single().Key);
        vm.SearchText = "";
        vm.ToggleSidebar();
        Assert.IsTrue(vm.MenuItems.Where(x => keys.Contains(x.Key)).All(x => x.DisplayTitle.Length == 2));
        vm.ConfigureAccess(true, false);
        Assert.IsFalse(vm.ShowShopSection);
        Assert.IsFalse(vm.VisibleItems.Any(x => keys.Contains(x.Key)));
        vm.ConfigureAccess(false, false);
        Assert.IsEmpty(vm.MenuItems);
    }
    [TestMethod]
    public void RestartRestoresAllGroupChoicesWithoutOpeningTheInitialPageGroup()
    {
        var preferences=new Dictionary<string,bool>();
        AdminNavigationExpansionState LoadState()=>new(
            (key,fallback)=>preferences.GetValueOrDefault(key,fallback),
            (key,value)=>preferences[key]=value);

        var original=new AdminNavigationViewModel(expansionState:LoadState());
        original.ConfigureAccess(true,false);
        original.ToggleShopGroup();original.ToggleProductTemplateGroup();
        original.ToggleSystemMaintenanceGroup();original.ToggleCustomerGroup();
        original.ToggleProductTemplateGroup();

        var restarted=new AdminNavigationViewModel(expansionState:LoadState());
        restarted.ConfigureAccess(true,false);
        restarted.SetCurrentSection("logs",revealGroup:false);
        Assert.IsFalse(restarted.IsShopGroupExpanded);
        Assert.IsTrue(restarted.IsProductTemplateGroupExpanded);
        Assert.IsFalse(restarted.IsSystemMaintenanceGroupExpanded);
        Assert.IsFalse(restarted.IsCustomerGroupExpanded);
        Assert.AreEqual("logs",restarted.SelectedKey);
        Assert.HasCount(4,preferences);

        restarted.SetCurrentSection("message-settings");
        var nextRestart=new AdminNavigationViewModel(expansionState:LoadState());
        Assert.IsTrue(nextRestart.IsSystemMaintenanceGroupExpanded);
        Assert.IsFalse(nextRestart.IsShopGroupExpanded);
        Assert.IsFalse(nextRestart.IsCustomerGroupExpanded);
    }

    [TestMethod]
    [DataRow("checkout", AdminNavigationViewModel.ShopGroupKey)]
    [DataRow("template-brands", AdminNavigationViewModel.ProductTemplateGroupKey)]
    [DataRow("message-settings", AdminNavigationViewModel.SystemMaintenanceGroupKey)]
    [DataRow("customer-roles", AdminNavigationViewModel.CustomerGroupKey)]
    [DataRow("community-districts", AdminNavigationViewModel.CommunityGroupKey)]
    [DataRow("platform-finance-close", AdminNavigationViewModel.PlatformFinanceGroupKey)]
    public void NavigationPreservesCollapsedGroupsAndOpensOnlyDestinationGroup(string section, string groupKey)
    {
        var state=new AdminNavigationExpansionState();
        var source=new AdminNavigationViewModel(expansionState:state);
        source.ConfigureAccess(true,false);
        source.ToggleShopGroup();source.ToggleProductTemplateGroup();
        source.ToggleSystemMaintenanceGroup();source.ToggleCustomerGroup();source.ToggleCommunityGroup();
        source.TogglePlatformFinanceGroup();

        var destination=new AdminNavigationViewModel(expansionState:state);
        destination.ConfigureAccess(true,false);
        destination.SetCurrentSection(section);
        CollectionAssert.AreEqual(new[]{groupKey},destination.MenuItems.Where(x=>x.IsGroupExpanded).Select(x=>x.Key).ToArray());

        source.RestoreGroupExpansion();
        CollectionAssert.AreEqual(new[]{groupKey},source.MenuItems.Where(x=>x.IsGroupExpanded).Select(x=>x.Key).ToArray());
        Assert.AreEqual(section,destination.SelectedKey);
    }

    [TestMethod]
    public void SearchDoesNotSaveTemporaryGroupExpansionAcrossPages()
    {
        var state=new AdminNavigationExpansionState();
        var source=new AdminNavigationViewModel(expansionState:state);
        source.ConfigureAccess(true,false);source.ToggleShopGroup();
        source.ToggleProductTemplateGroup();source.ToggleCustomerGroup();
        source.SearchText="商品品牌";
        Assert.IsTrue(source.MenuItems.Single().IsGroupExpanded);

        var destination=new AdminNavigationViewModel(expansionState:state);
        destination.ConfigureAccess(true,false);destination.SetCurrentSection("message-settings");
        Assert.IsFalse(destination.IsShopGroupExpanded);
        Assert.IsFalse(destination.IsProductTemplateGroupExpanded);
        Assert.IsFalse(destination.IsCustomerGroupExpanded);
        Assert.IsTrue(destination.IsSystemMaintenanceGroupExpanded);
    }

    [TestMethod]
    public void CustomerManagementGroupsListAndRolesAndRevealsCurrentChild()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(true,false);
        var group=vm.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.CustomerGroupKey);
        Assert.IsTrue(group.IsGroupHeader);Assert.AreEqual("客户管理",group.Title);
        CollectionAssert.AreEqual(new[]{"客户列表","客户角色"},group.Children.Select(x=>x.Title).ToArray());
        Assert.AreEqual("PlatformCustomerList",vm.Select("customers")?.Route);
        Assert.AreEqual("PlatformCustomerRole",vm.Select("customer-roles")?.Route);
        vm.ToggleCustomerGroup();Assert.IsFalse(group.HasVisibleChildren);
        vm.SearchText="客户角色";Assert.AreEqual("customer-roles",group.Children.Single().Key);
        vm.SearchText="";Assert.IsFalse(group.HasVisibleChildren);
        vm.SetCurrentSection("customer-roles");Assert.IsTrue(vm.IsCustomerGroupExpanded);
        Assert.IsTrue(group.HasActiveChild);Assert.IsTrue(group.Children.Single(x=>x.Key=="customer-roles").IsSelected);
        vm.ConfigureAccess(false,true);Assert.IsNull(vm.Select("customer-roles"));
        Assert.IsFalse(vm.MenuItems.Any(x=>x.Key==AdminNavigationViewModel.CustomerGroupKey));
    }
    [TestMethod]
    public void CommunityManagementIsAnAdministratorTopLevelGroupWithEditableDistrictRoutes()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(true,false);
        var group=vm.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.CommunityGroupKey);
        Assert.AreEqual("小区管理",group.Title);Assert.IsTrue(group.IsGroupHeader);
        CollectionAssert.AreEqual(new[]{"小区财务","小区列表","增加小区","团长任命","店铺归属"},group.Children.Select(x=>x.Title).ToArray());
        Assert.IsFalse(vm.MenuItems.Any(x=>x.Key=="community-districts"));
        vm.ToggleCommunityGroup();Assert.IsFalse(group.HasVisibleChildren);
        vm.SetCurrentSection("community-composition");Assert.IsTrue(group.HasActiveChild);Assert.IsTrue(group.HasVisibleChildren);
        Assert.IsTrue(vm.Select("community-composition").Route.EndsWith("mode=shops"));
        vm.ConfigureAccess(false,false,captain:true);Assert.IsFalse(vm.MenuItems.Any(x=>x.Key==AdminNavigationViewModel.CommunityGroupKey));
        Assert.IsNull(vm.Select("community-create"));
    }
    [TestMethod]
    public void SystemMaintenanceGroupsExistingRoutesAndRevealsSearchAndCurrentPage()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(true,false);
        var group=vm.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.SystemMaintenanceGroupKey);
        Assert.AreEqual("系统维护",group.Title);Assert.IsTrue(group.IsGroupHeader);
        CollectionAssert.AreEqual(new[]{"activities","logs","currencies","message-settings","festival-calendar","financial-advisors","ledger-recognition-rules","help-center"},group.Children.Select(x=>x.Key).ToArray());
        Assert.IsFalse(vm.MenuItems.Any(x=>x.Key is "activities" or "logs" or "message-settings"));
        Assert.IsTrue(group.HasActiveChild);
        vm.ToggleSystemMaintenanceGroup();Assert.IsFalse(group.HasVisibleChildren);Assert.AreEqual("logs",vm.SelectedKey);
        vm.SearchText="私信";Assert.AreEqual("message-settings",group.Children.Single().Key);
        vm.SearchText="系统维护";Assert.HasCount(8,group.Children);
        vm.SearchText="";Assert.IsFalse(group.HasVisibleChildren);
        vm.SetCurrentSection("activities");Assert.IsTrue(vm.IsSystemMaintenanceGroupExpanded);
        Assert.IsTrue(group.Children.Single(x=>x.Key=="activities").IsSelected);
        Assert.AreEqual("PlatformActivityList",vm.Select("activities")?.Route);
        Assert.AreEqual("PlatformLogList",vm.Select("logs")?.Route);
        Assert.AreEqual("MessageSettings",vm.Select("message-settings")?.Route);
        Assert.AreEqual("CommunityCaptainWorkspace?section=辖区与任命&mode=appointments",vm.Select("community-captains")?.Route);
        vm.ConfigureAccess(false,true);Assert.IsFalse(vm.MenuItems.Any(x=>x.Key==AdminNavigationViewModel.SystemMaintenanceGroupKey));
    }
    [TestMethod]
    public void CaptainMaintenanceShowsLocalDutiesWithoutAdministratorOrShopFinancePowers()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(false,false,captain:true);
        Assert.IsTrue(vm.IsAuthorized);Assert.AreEqual("小区维护",vm.RoleDescription);
        foreach(var key in new[]{"community-dashboard","community-shops","community-customers","community-work","community-complaints","community-decisions","community-notices","community-reports","community-office"})
            Assert.IsNotNull(vm.Select(key));
        foreach(var key in new[]{"logs","customers","customer-roles","template-products","currencies","message-settings","community-captains","financial-advisors","checkout","shop-finance-vouchers"})
            Assert.IsNull(vm.Select(key));
        vm.ConfigureAccess(false,false);Assert.IsEmpty(vm.MenuItems);Assert.IsFalse(vm.IsAuthorized);
    }
    [TestMethod]
    public void ProductTemplatesGroupHasTwoRoutesSupportsSearchAndUsesPlatformPermissions()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(true,false);
        var group=vm.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.ProductTemplateGroupKey);
        Assert.AreEqual("商品模板",group.Title);Assert.IsTrue(group.IsGroupHeader);
        CollectionAssert.AreEqual(new[]{"商品列表","商品分类","商品标签","商品品牌","商品属性","属性组合"},group.Children.Select(x=>x.Title).ToArray());
        Assert.AreEqual("PlatformProductList",vm.Select("template-products")?.Route);
        Assert.AreEqual("PlatformProductCategory",vm.Select("template-categories")?.Route);
        Assert.AreEqual("PlatformProductTag",vm.Select("template-tags")?.Route);
        Assert.AreEqual("PlatformProductBrand",vm.Select("template-brands")?.Route);
        vm.ToggleProductTemplateGroup();Assert.IsFalse(group.HasVisibleChildren);Assert.IsTrue(vm.IsShopGroupExpanded);
        vm.SearchText="商品分类";Assert.HasCount(1,group.Children);Assert.AreEqual("template-categories",group.Children.Single().Key);
        vm.SearchText="";vm.SetCurrentSection("template-products");Assert.IsTrue(vm.IsProductTemplateGroupExpanded);
        Assert.IsTrue(group.HasActiveChild);Assert.IsTrue(group.Children.Single(x=>x.Key=="template-products").IsSelected);
        vm.ToggleProductTemplateGroup();vm.SetCurrentSection("product-attributes");
        Assert.IsTrue(vm.IsProductTemplateGroupExpanded);Assert.IsTrue(group.Children.Single(x=>x.Key=="product-attributes").IsSelected);
        Assert.IsTrue(vm.ShowProductAttributes);
        vm.ConfigureAccess(false,true);Assert.IsNull(vm.Select("template-products"));
        Assert.IsNull(vm.Select("template-tags"));
        Assert.IsNull(vm.Select("template-brands"));
        Assert.IsFalse(vm.MenuItems.Any(x=>x.Key==AdminNavigationViewModel.ProductTemplateGroupKey));
        var shopProducts=vm.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.ShopProductGroupKey);
        CollectionAssert.AreEqual(new[]{"商品列表","商品分类","商品标签","商品品牌","商品组合","供货商","商品属性","属性组合"},shopProducts.Children.Select(x=>x.Title).ToArray());
        vm.ToggleShopProductGroup();Assert.IsFalse(shopProducts.HasVisibleChildren);
        vm.SearchText="商品标签";Assert.AreEqual("shop-product-tags",shopProducts.Children.Single().Key);
        vm.SearchText="";Assert.IsFalse(shopProducts.HasVisibleChildren);
        vm.SetCurrentSection("shop-product-attributes");Assert.IsTrue(vm.IsShopProductGroupExpanded);
        Assert.IsTrue(shopProducts.HasActiveChild);
        Assert.AreEqual("ShopAttributeDefinitions", vm.Select("shop-product-attributes")?.Route);
        Assert.IsFalse(vm.ShowProductAttributes);
        vm.Select("shop-combinations");Assert.IsTrue(vm.ShowCombinations);Assert.IsFalse(vm.ShowProductAttributes);
    }
    [TestMethod]
    public void ChildPageHighlightsItsSectionAndSharesDesktopCollapsePreference()
    {
        var vm = new AdminNavigationViewModel();
        vm.ConfigureAccess(true, false);
        Assert.AreEqual("logs", vm.SelectedKey);
        Assert.AreEqual("日志查看", vm.CurrentTitle);
        Assert.IsTrue(vm.SetCurrentSection("applications"));
        Assert.AreEqual("店铺列表", vm.CurrentTitle);
        Assert.IsTrue(vm.VisibleItems.Single(item => item.Key == "applications").IsSelected);
        vm.RestoreExpanded(false);
        Assert.IsTrue(vm.SidebarVisible);
        Assert.AreEqual(64d, vm.SidebarWidth);
        vm.SetViewport(390);
        vm.RestoreExpanded(true);
        Assert.IsFalse(vm.SidebarVisible);
        vm.ToggleSidebar();
        Assert.IsTrue(vm.ScrimVisible);
        vm.SetViewport(1200);
        Assert.IsTrue(vm.IsExpanded);
        vm.ConfigureAccess(false, true);
        Assert.IsFalse(vm.SetCurrentSection("applications"));
        Assert.AreEqual("shop-home", vm.SelectedKey);
    }

    [TestMethod]
    public void MenuUsesCurrentAdministratorPermissions()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(false,false);
        Assert.IsFalse(vm.IsAuthorized);Assert.IsTrue(vm.ShowAccessDenied);Assert.IsEmpty(vm.VisibleItems);
        Assert.IsNull(vm.Select("applications"));
        Assert.IsNull(vm.Select("customers"));
        Assert.IsNull(vm.Select("shop-categories"));
        Assert.IsNull(vm.Select("activities"));
        Assert.IsNull(vm.Select("logs"));
        vm.ConfigureAccess(false,true);
        Assert.IsTrue(vm.VisibleItems.Any(x=>x.Key=="checkout"));
        Assert.AreEqual("ShopWorkspace?manage=true",vm.Select("my-shops")?.Route);
        foreach (var section in new[] { "shop-orders", "shop-returns", "shop-finance-inventory" })
            Assert.AreEqual($"ShopOperationsWorkspace?section={section}", vm.Select(section)?.Route);
        Assert.IsNull(vm.Select("applications"));
        Assert.IsNull(vm.Select("shop-categories"));
        Assert.IsNull(vm.Select("activities"));
        Assert.IsNull(vm.Select("logs"));
        Assert.IsNull(vm.Select("agreement"));
        Assert.IsNull(vm.Select("customers"));
        vm.ConfigureAccess(true,false);
        Assert.IsNull(vm.Select("shop-orders"));
        Assert.IsNull(vm.Select("shop-returns"));
        Assert.IsNull(vm.Select("shop-finance-inventory"));
        Assert.IsFalse(vm.VisibleItems.Any(x => x.Key == "overview" || x.Group == "导航"));
        Assert.AreEqual("PlatformShopList",vm.Select("applications")?.Route);
        Assert.AreEqual("PlatformCustomerList",vm.Select("customers")?.Route);
        Assert.AreEqual("PlatformShopCategory",vm.Select("shop-categories")?.Route);
        Assert.AreEqual("PlatformActivityList",vm.Select("activities")?.Route);
        Assert.AreEqual("PlatformLogList",vm.Select("logs")?.Route);
        var items = vm.VisibleItems.ToList();
        Assert.AreEqual("店铺列表", items.Single(item => item.Key == "applications").Title);
        Assert.IsTrue(vm.SetCurrentSection("customers"));
        Assert.AreEqual("客户列表", vm.CurrentTitle);
        Assert.IsTrue(vm.VisibleItems.Single(item => item.Key == "customers").IsSelected);
        Assert.AreEqual("ShopRegistration",vm.Select("registration")?.Route);
        Assert.AreEqual("ShopAgreementAdmin",vm.Select("agreement")?.Route);
        Assert.AreEqual("MessageSettings",vm.Select("message-settings")?.Route);
    }
    [TestMethod]
    public void CollapseKeepsEveryMenuItemReachableAndRestoresDesktopPreference()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(true,false);vm.SetViewport(1400);
        vm.ToggleSidebar();Assert.AreEqual(64d,vm.SidebarWidth);Assert.IsTrue(vm.SidebarVisible);
        Assert.IsTrue(vm.VisibleItems.All(x=>x.DisplayTitle.Length<=2));
        vm.SetViewport(390);Assert.IsFalse(vm.SidebarVisible);vm.ToggleSidebar();Assert.IsTrue(vm.ScrimVisible);
        Assert.IsTrue(vm.SidebarWidth<=366);
        vm.Select("checkout");Assert.IsFalse(vm.IsExpanded);Assert.IsTrue(vm.ShowCheckout);
        vm.SetViewport(1400);Assert.IsFalse(vm.IsExpanded);Assert.AreEqual(64d,vm.SidebarWidth);
    }
    [TestMethod]
    public void SearchFiltersPermittedItemsAndSelectionChangesOnePanel()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(true,true);vm.SearchText="协议";
        Assert.HasCount(1,vm.VisibleItems);Assert.AreEqual("agreement",vm.VisibleItems[0].Key);
        vm.SearchText = "店铺管理";
        CollectionAssert.AreEquivalent(
            new[] { "applications", "shop-categories", "registration", "agreement", "shop-opening-management", "shop-backups", "shop-financial-services", "shop-currency", "shop-business-hours", "shop-location", "my-shops", "checkout" },
            vm.VisibleItems.Select(item => item.Key).ToArray());
        vm.SearchText="";vm.Select("product-attributes");
        Assert.IsTrue(vm.ShowProductAttributes);Assert.IsFalse(vm.ShowCheckout);Assert.IsFalse(vm.ShowCombinations);
        Assert.AreEqual("商品属性",vm.CurrentTitle);Assert.IsTrue(vm.VisibleItems.Single(x=>x.Key=="product-attributes").IsSelected);
        vm.ToggleSidebar();Assert.AreEqual("product-attributes",vm.SelectedKey);
        vm.ConfigureAccess(false,false);Assert.IsFalse(vm.ShowProductAttributes);Assert.IsTrue(vm.ShowAccessDenied);
    }
    [TestMethod]
    public void ShopAccordionPreservesRoutesAndRevealsSearchAndCurrentPage()
    {
        // 把母项→子项树拍平成 Key 序列，让断言验证「行为」而非「子项挂在第几层」。
        static IEnumerable<string> Flatten(IReadOnlyList<AdminNavigationItem> items)
            => items.SelectMany(item => new[] { item.Key }.Concat(item.Children.Select(child => child.Key)));

        var vm = new AdminNavigationViewModel();
        vm.ConfigureAccess(true, false);
        var children = new[] { "applications", "shop-categories", "registration", "agreement", "checkout" };

        // 店铺组保留 5 个子项，商品属性与属性组合由商品模板组承载。
        // 重构前这些子项平铺在 MenuItems.Skip(1)，现改为母项→子项两级树，
        // 以便子项区共享同一个背景与同一条导引线（拼接式背景会因列表间距留下断缝）。
        var shopGroup = vm.MenuItems.Single(item => item.Key == AdminNavigationViewModel.ShopGroupKey);
        Assert.IsTrue(shopGroup.IsGroupHeader);
        Assert.IsTrue(shopGroup.HasVisibleChildren);
        CollectionAssert.AreEqual(children, shopGroup.Children.Select(item => item.Key).ToArray());

        var menuBeforeCollapse = vm.MenuItems;
        var childrenBeforeCollapse = shopGroup.Children;

        // 折叠母项：保留 Children 实例，仅隐藏整个子项区。
        vm.ToggleShopGroup();
        Assert.IsFalse(shopGroup.HasVisibleChildren);
        Assert.AreSame(menuBeforeCollapse, vm.MenuItems);
        Assert.AreSame(childrenBeforeCollapse, shopGroup.Children);
        Assert.AreEqual("logs", vm.SelectedKey);
        Assert.IsTrue(Flatten(vm.MenuItems).Contains("logs"));

        // 搜索穿透折叠：命中项重新出现在 Children 里，未命中的不出现。
        vm.SearchText = "协议";
        Assert.IsTrue(shopGroup.Children.Any(item => item.Key == "agreement"));
        Assert.IsFalse(shopGroup.Children.Any(item => item.Key == "applications"));
        Assert.AreEqual("ShopAgreementAdmin", vm.Select("agreement")?.Route);

        vm.SearchText = "";
        // SetCurrentSection 自动展开母项：选中态落在子项上，「子树命中」标记落在母项上。
        vm.SetCurrentSection("checkout");
        Assert.IsTrue(vm.IsShopGroupExpanded);
        Assert.IsTrue(shopGroup.Children.Single(item => item.Key == "checkout").IsSelected);
        Assert.IsTrue(shopGroup.HasActiveChild);

        // 权限收窄到店铺管理员：platform-only 项既不在顶层也不在任何 Children 里。
        vm.ConfigureAccess(false, true);
        var visible = Flatten(vm.MenuItems).ToArray();
        Assert.IsFalse(visible.Contains("applications") || visible.Contains("agreement") || visible.Contains("registration"));

        vm.ConfigureAccess(false, false);
        Assert.IsEmpty(vm.MenuItems);
    }

    [TestMethod]
    public void NarrowLayoutStartsClosedAndExternalNavigationClosesOverlay()
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(true,false);vm.SetViewport(360);
        Assert.IsTrue(vm.IsNarrow);Assert.IsFalse(vm.IsExpanded);Assert.AreEqual(0d,vm.SidebarColumnWidth.Value);
        vm.ToggleSidebar();Assert.IsTrue(vm.ScrimVisible);Assert.AreEqual(2,vm.SidebarColumnSpan);
        Assert.AreEqual("PlatformShopList",vm.Select("applications")?.Route);Assert.IsFalse(vm.ScrimVisible);
        vm.SetViewport(1200);Assert.IsTrue(vm.IsExpanded);Assert.AreEqual(240d,vm.SidebarWidth);
    }
}
