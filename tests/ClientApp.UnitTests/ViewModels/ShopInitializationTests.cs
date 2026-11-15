using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;
[TestClass]
public class ShopInitializationTests
{
    [TestMethod]
    public async Task PendingListStatusSurvivesReopeningAndStartsOnlyAfterConfirmation()
    {
        var service=new InitializationService();var dialogs=new Dialogs();
        var first=new PlatformShopListViewModel(service,new MockNavigationService(),service,dialogs);
        await first.InitializeAsync();
        Assert.IsTrue(first.Shops[0].CanInitialize);Assert.Contains("待初始化",first.Shops[0].StatusText);
        await first.InitializeShopCommand.ExecuteAsync(first.Shops[0]);
        Assert.AreEqual(0,service.Starts);Assert.IsTrue(first.Shops[0].CanInitialize);
        var reopened=new PlatformShopListViewModel(service,new MockNavigationService(),service,dialogs);
        await reopened.InitializeAsync();Assert.IsTrue(reopened.Shops[0].CanInitialize);
        dialogs.Accept=true;
        await reopened.InitializeShopCommand.ExecuteAsync(reopened.Shops[0]);
        Assert.AreEqual(1,service.Starts);Assert.AreEqual(2,dialogs.Calls);
        Assert.AreEqual((byte)1,reopened.Shops[0].DatabaseProvisioningStatus);
        Assert.IsFalse(reopened.Shops[0].CanInitialize);
    }
    [TestMethod]
    public async Task ConfirmationRechecksFinishedStateAndDoesNotStartTwice()
    {
        var service=new InitializationService();
        var dialogs=new Dialogs{Accept=true,OnConfirm=()=>service.Status=2};
        var result=await ShopInitialization.ConfirmAndStartAsync(12,"测试店",service,dialogs,CancellationToken.None);
        Assert.AreEqual((byte)2,result.DatabaseProvisioningStatus);Assert.AreEqual(0,service.Starts);
    }
    [TestMethod]
    public async Task ChangedDisabledStateBlocksListInitialization()
    {
        var service=new InitializationService();var dialogs=new Dialogs{Accept=true};
        var vm=new PlatformShopListViewModel(service,new MockNavigationService(),service,dialogs);
        await vm.InitializeAsync();service.Disabled=true;
        await vm.InitializeShopCommand.ExecuteAsync(vm.Shops[0]);
        Assert.AreEqual(0,dialogs.Calls);Assert.AreEqual(0,service.Starts);
        Assert.IsFalse(vm.Shops[0].CanInitialize);
    }
    [TestMethod]
    public void OnlyEnabledAuthorizedPlatformShopsCanInitialize()
    {
        var pending=new ManagedShop{Id=12,State=1,ApplicationStatus=2};
        Assert.IsTrue(pending.CanInitialize);
        Assert.IsTrue((pending with{DatabaseProvisioningStatus=3}).CanInitialize);
        Assert.IsFalse((pending with{DatabaseProvisioningStatus=1}).CanInitialize);
        Assert.IsFalse((pending with{DatabaseProvisioningStatus=2}).CanInitialize);
        Assert.IsFalse((pending with{ApplicationStatus=1}).CanInitialize);
        Assert.IsFalse((pending with{ApplicationStatus=0}).CanInitialize);
        Assert.IsFalse((pending with{IsDisabled=true}).CanInitialize);
        Assert.IsFalse((pending with{HostingMode="self"}).CanInitialize);
    }
    private sealed class Dialogs:IDialogService
    {
        public bool Accept;public int Calls;public Action? OnConfirm;
        public Task ShowAlertAsync(string message,string title,string buttonLabel)=>Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message,string title,string accept,string cancel)
        {Calls++;OnConfirm?.Invoke();return Task.FromResult(Accept);}
    }
    private sealed class InitializationService:IShopRegistrationService,IShopManagementService
    {
        public byte Status;public int Starts;public bool Disabled;
        private ManagedShop Row=>new(){Id=12,Name="测试店",State=1,ApplicationStatus=2,DatabaseProvisioningStatus=Status,IsDisabled=Disabled};
        public Task<List<ManagedShop>> GetManagedShopsAsync(CancellationToken ct)=>Task.FromResult(new List<ManagedShop>{Row});
        public Task<ManagedShop> GetManagedShopAsync(int id,CancellationToken ct)=>Task.FromResult(Row);
        public Task<ManagedShop> ChangeShopStatusAsync(int id,ChangeShopStatusRequest request,CancellationToken ct)=>throw new NotSupportedException();
        public Task<PlatformShopSummary> GetShopAsync(int id,CancellationToken ct)=>Task.FromResult(new PlatformShopSummary(id,"测试店",1,Guid.NewGuid(),Status==2?"shop_db":null,Status,true));
        public Task<ShopProvisioningStart> ProvisionAsync(int id,CancellationToken ct)
        {Starts++;Status=1;return Task.FromResult(new ShopProvisioningStart(id,1,true,"已启动"));}
        public Task<List<PlatformShopSummary>> GetShopsAsync(CancellationToken ct)=>throw new NotSupportedException();
        public Task<PlatformShopSummary> RegisterAsync(RegisterShopRequest request,CancellationToken ct)=>throw new NotSupportedException();
    }
}
