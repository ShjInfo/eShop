using System.Net;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ShopBusinessHoursTests
{
    private static (ShopBusinessHoursViewModel Model, HoursService Service, CustomerContext Customer) Create(int shop=12)
    {
        var customer=new CustomerContext();
        customer.TrySetIdentity(customer.Current.Scope,new(){UserId="owner",PreferredUsername="owner"});
        var service=new HoursService();
        var model=new ShopBusinessHoursViewModel(service,service,customer,new MockNavigationService());
        model.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",shop}});
        return (model,service,customer);
    }
    private static ShopBusinessHoursSettings Settings(long revision=7)=>new(true,"Asia/Shanghai",
        [new(0,[new("00:00","24:00")]),new(1,[new("09:00","12:00"),new("13:00","18:00")]),new(6,[new("22:00","02:00")])],
        [new(new DateOnly(2026,12,1),[])],revision);

    [TestMethod]
    public async Task NativeEditorRoundTripsSplitPeriodsMidnightAndFullDayWithBackendRevision()
    {
        var (vm,service,_)=Create(); await vm.InitializeAsync();
        Assert.IsTrue(vm.CanSave); Assert.AreEqual(7,vm.Weekly.Count);
        Assert.AreEqual(1,vm.Weekly[0].Mode); Assert.AreEqual("次日结束",vm.Weekly[6].Periods.Single().NextDayNote);
        Assert.AreEqual(2,vm.Weekly[1].Periods.Count);
        vm.Weekly[1].Periods[1].End=TimeSpan.Zero;
        Assert.AreEqual("至次日零点",vm.Weekly[1].Periods[1].NextDayNote);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(12,service.LastShop);
        Assert.AreEqual(7L,service.Saved!.Revision);
        Assert.AreEqual("24:00",service.Saved.Weekly[1].Periods[1].End);
        Assert.AreEqual(new ShopBusinessPeriod("00:00","24:00"),service.Saved.Weekly[0].Periods.Single());
        Assert.AreEqual(new DateOnly(2026,12,1),service.Saved.Exceptions.Single().Date);
        Assert.IsFalse(vm.IsDirty); Assert.Contains("已保存",vm.Message);
        vm.Stop(); await vm.InitializeAsync();
        vm.Weekly[6].Periods[0].Start=TimeSpan.FromHours(23);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(8L,service.Saved.Revision);
        Assert.AreEqual("23:00",service.Saved.Weekly[6].Periods[0].Start);
        vm.Stop();
    }
    [TestMethod]
    public async Task ConflictKeepsUnsavedSelectionsAndRequiresReloadOfWebChanges()
    {
        var (vm,service,_)=Create(); await vm.InitializeAsync();
        vm.Weekly[1].Periods[0].Start=TimeSpan.FromHours(10);
        service.Error=new ShopOperationsRequestException(HttpStatusCode.Conflict,"stale");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.NeedsReload); Assert.IsFalse(vm.CanSave);
        Assert.AreEqual(TimeSpan.FromHours(10),vm.Weekly[1].Periods[0].Start);
        await vm.SaveCommand.ExecuteAsync(null); Assert.AreEqual(1,service.SaveCalls);
        service.Error=null; service.Configuration=Settings(9);
        await vm.ReloadAsync(); await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(9L,service.Saved!.Revision); vm.Stop();
    }
    [TestMethod]
    public async Task AccountChangeDuringLoadCannotDisplayOldShopAndSaveCannotCrossAccounts()
    {
        var (vm,service,customer)=Create();
        service.WaitGet=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading=vm.InitializeAsync();
        customer.TrySetIdentity(customer.Current.Scope,new(){UserId="other",PreferredUsername="other"});
        service.WaitGet.SetResult(Settings()); await loading;
        Assert.IsFalse(vm.Ready); Assert.IsNull(vm.CurrentShop); Assert.AreEqual(0,vm.Weekly.Count);
        await vm.SaveCommand.ExecuteAsync(null); Assert.AreEqual(0,service.SaveCalls); vm.Stop();
    }
    [TestMethod]
    public async Task AccountChangeDuringSaveSuppressesOldReceiptAndClearsPrivateEditor()
    {
        var (vm,service,customer)=Create(); await vm.InitializeAsync();
        service.WaitSave=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var saving=vm.SaveCommand.ExecuteAsync(null);
        customer.Clear(); service.WaitSave.SetResult(Settings(8)); await saving;
        Assert.IsNull(vm.CurrentShop); Assert.IsFalse(vm.Ready); Assert.AreEqual(0,vm.Exceptions.Count);
        Assert.DoesNotContain("已保存",vm.Message); vm.Stop();
    }
    [TestMethod]
    public async Task InterruptedSaveRequiresReadBeforeAnyRetry()
    {
        var (vm,service,_)=Create(); await vm.InitializeAsync();
        service.WaitSave=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var saving=vm.SaveCommand.ExecuteAsync(null);
        vm.Stop(); service.WaitSave.SetResult(Settings(8)); await saving;
        await vm.InitializeAsync();
        Assert.IsTrue(vm.NeedsReload); Assert.IsFalse(vm.CanSave);
        await vm.SaveCommand.ExecuteAsync(null); Assert.AreEqual(1,service.SaveCalls); vm.Stop();
    }
    [TestMethod]
    public async Task StaffForeignRouteAndRevokedOwnerNeverWriteSettings()
    {
        var (foreign,service,_)=Create(13); await foreign.InitializeAsync();
        Assert.IsFalse(foreign.Ready); Assert.AreEqual(0,service.GetCalls); foreign.Stop();
        var (staff,staffService,_)=Create(); staffService.Directory=[new(12,"本店","","",false,Role:"Cashier")];
        await staff.InitializeAsync(); Assert.IsFalse(staff.Ready); Assert.AreEqual(0,staffService.GetCalls); staff.Stop();
        var (owner,ownerService,_)=Create(); await owner.InitializeAsync(); ownerService.Directory=[];
        await owner.SaveCommand.ExecuteAsync(null); Assert.IsFalse(owner.CanSave); Assert.AreEqual(0,ownerService.SaveCalls); owner.Stop();
    }
    [TestMethod]
    public async Task DatesAndIncompleteNewPeriodsAreCheckedWithoutLosingSelections()
    {
        var (vm,service,_)=Create(); await vm.InitializeAsync();
        vm.AddException(); await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("选择日期",vm.Message); Assert.AreEqual(0,service.SaveCalls);
        vm.Exceptions.Last().Date=vm.Exceptions.First().Date;
        await vm.SaveCommand.ExecuteAsync(null); Assert.Contains("重复",vm.Message);
        vm.Exceptions.Last().Date=new DateTime(2026,12,2);
        vm.Exceptions.Last().Mode=2; vm.Exceptions.Last().AddPeriod();
        await vm.SaveCommand.ExecuteAsync(null); Assert.Contains("开始和结束时间",vm.Message);
        Assert.AreEqual(0,service.SaveCalls);
        vm.Exceptions.Last().RemovePeriod(vm.Exceptions.Last().Periods.Last());
        await vm.SaveCommand.ExecuteAsync(null); Assert.AreEqual(1,service.SaveCalls); vm.Stop();
    }
    [TestMethod]
    public async Task TransportFailureDoesNotReplayPutOrDiscardDraft()
    {
        var (vm,service,_)=Create(); await vm.InitializeAsync();
        vm.Enabled=false; service.Error=new HttpRequestException("reply lost");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsDirty); Assert.IsTrue(vm.NeedsReload); Assert.IsFalse(vm.Enabled);
        await vm.SaveCommand.ExecuteAsync(null); Assert.AreEqual(1,service.SaveCalls); vm.Stop();
    }
    [TestMethod]
    public async Task BackendValidationPreservesSelectionsAndLetsOwnerCorrectThem()
    {
        var (vm,service,_)=Create(); await vm.InitializeAsync();
        vm.Weekly[1].Periods[0].End=TimeSpan.FromHours(14);
        service.Error=new ShopOperationsRequestException(HttpStatusCode.BadRequest,"每周营业时段重叠，请检查跨午夜时段。");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("时段重叠",vm.Message); Assert.IsTrue(vm.CanSave); Assert.IsTrue(vm.IsDirty);
        Assert.AreEqual(TimeSpan.FromHours(14),vm.Weekly[1].Periods[0].End);
        service.Error=null; vm.Weekly[1].Periods[0].End=TimeSpan.FromHours(12);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("已保存",vm.Message); vm.Stop();
    }
    [TestMethod]
    public async Task BackendSwitchClearsEditorAndRejectsOldShopSave()
    {
        var settings=new MockSettingsService{GatewayCatalogEndpointBase="https://first.example"};
        var customer=new CustomerContext(settings);customer.TrySetIdentity(customer.Current.Scope,new(){UserId="owner",PreferredUsername="owner"});
        var service=new HoursService(); var vm=new ShopBusinessHoursViewModel(service,service,customer,new MockNavigationService());
        await vm.InitializeAsync(); Assert.IsTrue(vm.Ready);
        settings.GatewayCatalogEndpointBase="https://second.example";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.Ready); Assert.IsNull(vm.CurrentShop); Assert.AreEqual(0,service.SaveCalls); vm.Stop();
    }
    [TestMethod]
    public void HoursMenuBelongsToShopOwnerWorkspaceAndStaysHiddenForStaffAndCustomers()
    {
        var menu=new AdminNavigationViewModel(); menu.ConfigureAccess(false,true);
        Assert.AreEqual("ShopBusinessHours",menu.Select("shop-business-hours")!.Route);
        menu.ConfigureAccess(false,true,staffOnly:true); Assert.IsNull(menu.Select("shop-business-hours"));
        menu.ConfigureAccess(true,false); Assert.IsNull(menu.Select("shop-business-hours"));
        menu.ConfigureAccess(false,false); Assert.IsNull(menu.Select("shop-business-hours"));
    }

    private sealed class HoursService : IShopBusinessHoursService,IShopWorkspaceService
    {
        public ShopBusinessHoursSettings Configuration=Settings(); public ShopBusinessHoursSettings? Saved;
        public List<ShopDirectoryEntry> Directory=[new(12,"本店","","",true,Role:"Owner")];
        public TaskCompletionSource<ShopBusinessHoursSettings>? WaitGet,WaitSave;
        public Exception? Error; public int SaveCalls,GetCalls,LastShop;
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct)=>Task.FromResult(Directory);
        public Task<ShopBusinessHoursSettings> GetBusinessHoursAsync(int id,CancellationToken ct)
        { GetCalls++; LastShop=id; return WaitGet?.Task??Task.FromResult(Configuration); }
        public Task<ShopBusinessHoursSettings> SaveBusinessHoursAsync(int id,ShopBusinessHoursSettings input,CancellationToken ct)
        {
            SaveCalls++; LastShop=id; Saved=input;
            if(Error is not null)throw Error;
            Configuration=input with{Revision=input.Revision+1};
            return WaitSave?.Task??Task.FromResult(Configuration);
        }
        public Task<ShopProductPage> GetStoreProductsAsync(int shop,bool management,int page,string search,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopProduct> SaveStoreProductAsync(int shop,ShopProduct product,CancellationToken ct)=>throw new NotSupportedException();
        public Task DeleteStoreProductAsync(int shop,int product,CancellationToken ct)=>throw new NotSupportedException();
    }
}
