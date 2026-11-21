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
    public void OpeningManagementRemainsInShopDecorationAfterInitialOpeningCompletes()
    {
        var vm=new AdminNavigationViewModel();
        vm.ConfigureAccess(false,true);
        vm.ConfigureOpeningAccess(new(1,40,0,true,true,"Owner"));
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
