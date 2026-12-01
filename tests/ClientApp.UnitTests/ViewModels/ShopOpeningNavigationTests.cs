using System.Net;
using System.Text;
using System.Text.Json;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopOpeningNavigationTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FinancialServicesRemainAccessibleWithoutEnablingBusinessOrGrantingStaffAccess(bool enabled)
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(false,true);
        var state=new ShopCapabilitiesDto(1,14,enabled?0:1,enabled,enabled,"Owner");
        vm.ConfigureOpeningAccess(state);
        var item=vm.Select("shop-financial-services");Assert.IsNotNull(item);
        Assert.AreEqual("财务顾问",item.Title);Assert.AreEqual("店铺管理",item.Group);
        Assert.IsFalse(ShopOpeningAccess.Menu(item.Key,state).Restricted);
        Assert.IsTrue(AdminNavigationViewModel.IsShopWorkspaceSection(item.Key));
        vm.ConfigureAccess(false,true,true);Assert.IsNull(vm.Select("shop-financial-services"));
        vm.ConfigureAccess(false,false);Assert.IsNull(vm.Select("shop-financial-services"));
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ShopServiceCostsRemainReadOnlyAndAccessibleBeforeAndAfterOpening(bool enabled)
    {
        var vm=new AdminNavigationViewModel();vm.ConfigureAccess(false,true);
        vm.ConfigureOpeningAccess(new(1,40,enabled?0:1,enabled,enabled,"Owner"));
        var item=vm.Select("shop-service-costs");
        Assert.IsNotNull(item);Assert.AreEqual("后台费用",item.Title);
        Assert.AreEqual("财务管理",item.Group);Assert.AreEqual("ShopServiceCosts",item.Route);
        Assert.IsTrue(AdminNavigationViewModel.IsShopWorkspaceSection(item.Key));
        Assert.IsFalse(ShopOpeningAccess.IsBusinessMenu(item.Key));
        vm.ConfigureAccess(false,false);Assert.IsNull(vm.Select("shop-service-costs"));
    }

    [TestMethod]
    public void OpeningManagementRemainsInShopDecorationAfterInitialOpeningCompletes()
    {
        var vm=new AdminNavigationViewModel();
        vm.ConfigureAccess(false,true);
        vm.ConfigureOpeningAccess(new(1,40,0,true,true,"Owner"));
        Assert.IsFalse(vm.CanContinueOpening);
        var entry=vm.Select("shop-opening-management");
        Assert.IsNotNull(entry);
        Assert.AreEqual("店铺管理",entry.Group);
        Assert.AreEqual("开店与期初管理",entry.Title);
        Assert.AreEqual("ShopOpeningManagement",entry.Route);
        vm.SearchText="期初管理";
        Assert.IsTrue(vm.VisibleItems.Any(item=>item.Key=="shop-opening-management"));
        Assert.IsNull(vm.Select("shop-finance-inventory-opening"));
    }

    [TestMethod]
    public void EveryShopWorkspaceMenuUsesTheSharedShopHeader()
    {
        var vm=new AdminNavigationViewModel();
        vm.ConfigureAccess(false,true);
        Assert.IsTrue(vm.VisibleItems.Any(item=>item.Key=="my-shops"));
        foreach(var item in vm.VisibleItems.Where(item=>item.Key!="help-center"))
            Assert.IsTrue(AdminNavigationViewModel.IsShopWorkspaceSection(item.Key),item.Key);
        foreach(var key in new[]{"logs","applications","customers","registration","currencies","help-center"})
            Assert.IsFalse(AdminNavigationViewModel.IsShopWorkspaceSection(key),key);
        Assert.IsFalse(AdminNavigationViewModel.IsShopWorkspaceSection(null!));
    }

    [TestMethod]
    public void SharedOpeningEntrySurvivesMenuChangesAndClearsWhenUnavailable()
    {
        var vm=new AdminNavigationViewModel();
        vm.ConfigureAccess(false,true);
        var changed=new List<string>();
        vm.PropertyChanged+=(_,e)=>changed.Add(e.PropertyName!);
        vm.ConfigureOpeningAccess(new(1,40,1,false,false,"Owner"));
        Assert.IsTrue(vm.CanContinueOpening);
        foreach(var section in new[]{"shop-currency","shop-products","shop-finance-inventory","checkout"})
        {
            vm.SetCurrentSection(section);
            vm.SearchText="无匹配菜单";
            Assert.IsTrue(vm.CanContinueOpening);
        }
        Assert.Contains(nameof(vm.CanContinueOpening),changed);
        vm.ConfigureOpeningAccess(null!);
        Assert.IsFalse(vm.CanContinueOpening);
        vm.ConfigureOpeningAccess(new(1,40,0,false,false,"Owner"));
        Assert.IsTrue(vm.CanContinueOpening);
        vm.ConfigureAccess(false,false);
        Assert.IsFalse(vm.CanContinueOpening);
    }

    [TestMethod]
    [DataRow("Owner",false,0,true)]
    [DataRow("Owner",false,1,true)]
    [DataRow("Owner",false,2,false)]
    [DataRow("Owner",true,0,false)]
    [DataRow("Viewer",false,0,false)]
    [DataRow("Cashier",false,1,false)]
    public void SharedOpeningEntryRequiresOwnerAndUnfinishedServerState(string role,bool enabled,int mode,bool visible)
    {
        var vm=new AdminNavigationViewModel();
        vm.ConfigureAccess(false,true);
        vm.ConfigureOpeningAccess(new(1,40,mode,enabled,enabled,role));
        Assert.AreEqual(visible,vm.CanContinueOpening);
    }

    [TestMethod]
    public void PermanentMenuDoesNotOfferInventoryInitializationEvenThroughSearch()
    {
        var vm=new AdminNavigationViewModel();
        vm.ConfigureAccess(false,true);
        Assert.IsNull(vm.Select("shop-finance-inventory-opening"));
        vm.SearchText="库存期初";
        Assert.IsEmpty(vm.VisibleItems);
        vm.SearchText="进销存";
        Assert.IsTrue(vm.VisibleItems.Any(item=>item.Key=="shop-finance-inventory"));
    }

    [TestMethod]
    [DataRow("Owner",false,true,false)]
    [DataRow("Viewer",false,false,false)]
    [DataRow("Owner",true,false,true)]
    [DataRow("Viewer",true,false,true)]
    public async Task InventoryEntryUsesServerStateAndKeepsTheSelectedShop(string role,bool enabled,bool continuation,bool records)
    {
        using var handler=new OpeningHandler(role,enabled);
        using var http=new HttpClient(handler);
        var identity=new IdentityMockService();await identity.SignInAsync();
        var service=new ShopRegistrationService(http,new MockSettingsService {GatewayCatalogEndpointBase="https://gateway.example"},identity);
        var navigation=new OpeningNavigation();
        var vm=new ShopOperationsViewModel(service,null!,new MockDialogService(),navigation);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",73291},{"section","shop-finance-inventory"}});
        await vm.InitializeAsync();
        Assert.AreEqual(enabled?"没有符合条件的记录。":"",vm.Message);
        Assert.AreEqual(continuation,vm.ShowContinueOpening);
        Assert.AreEqual(records,vm.ShowOpeningRecords);
        await vm.ContinueOpeningCommand.ExecuteAsync(null);
        await vm.OpeningRecordsCommand.ExecuteAsync(null);
        Assert.AreEqual(continuation||records?1:0,navigation.Calls.Count);
        if(navigation.Calls.Count==1)
        {
            var call=navigation.Calls.Single();
            Assert.AreEqual(continuation?"ShopInventoryOpening":"ShopOpeningRecords",call.Route);
            Assert.AreEqual(73291,call.Query["shopId"]);
        }
        // A failed refresh must clear the old shop's setup/record entry.
        handler.Fail=true;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.ShowContinueOpening);Assert.IsFalse(vm.ShowOpeningRecords);
        Assert.IsTrue(handler.ReadOnly);
        vm.Stop();
    }
    private sealed class OpeningHandler(string role,bool enabled):HttpMessageHandler
    {
        public bool Fail;
        public bool ReadOnly=true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            ReadOnly&=request.Method==HttpMethod.Get;
            object value=request.RequestUri!.AbsolutePath switch
            {
                var path when path.EndsWith("/directory")=>new[]{new ShopDirectoryEntry(73291,"本店","","",role=="Owner",Role:role)},
                var path when path.EndsWith("/capabilities")=>new ShopCapabilitiesDto(1,40,0,enabled,enabled,role),
                var path when path.EndsWith("/warehouses")=>Array.Empty<ShopWarehouseDto>(),
                _=>new {pageIndex=0,pageSize=20,count=0,data=Array.Empty<object>()}
            };
            return Task.FromResult(new HttpResponseMessage(Fail?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK)
            {Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json")});
        }
    }
    private sealed class OpeningNavigation:INavigationService
    {
        public List<(string Route,IDictionary<string,object> Query)> Calls {get;}=[];
        public Task InitializeAsync()=>Task.CompletedTask;
        public void SetAuthenticationState(bool value) { }
        public Task PopAsync()=>Task.CompletedTask;
        public Task NavigateToAsync(string route,IDictionary<string,object>? routeParameters=null)
        {Calls.Add((route,routeParameters!));return Task.CompletedTask;}
    }
}
