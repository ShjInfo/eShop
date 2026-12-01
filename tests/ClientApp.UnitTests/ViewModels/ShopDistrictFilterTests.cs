using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ShopDistrictFilterTests
{
    [TestMethod]
    public async Task DistrictFilterUsesStableIdentityIncludesEmptyAndUnassignedAndKeepsSelectionAfterRename()
    {
        var service=new DistrictService();var vm=new PlatformShopListViewModel(service,new MockNavigationService());
        await vm.InitializeAsync();Assert.HasCount(3,vm.Shops);Assert.HasCount(5,vm.DistrictFilters);
        vm.SelectedDistrictFilter=vm.DistrictFilters.Single(x=>x.Id==service.A);
        Assert.AreEqual(1,vm.Shops.Single().Id);Assert.AreEqual("甲小区",vm.Shops.Single().CommunityDistrictText);
        service.Name="甲小区新名称";await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual(service.A,vm.SelectedDistrictFilter.Id);Assert.AreEqual("甲小区新名称",vm.SelectedDistrictFilter.Name);Assert.AreEqual("甲小区新名称",vm.Shops.Single().CommunityDistrictText);
        vm.SelectedDistrictFilter=vm.DistrictFilters.Single(x=>x.Unassigned);Assert.AreEqual(3,vm.Shops.Single().Id);
        vm.SelectedDistrictFilter=vm.DistrictFilters.Single(x=>x.Id==service.Empty);Assert.IsEmpty(vm.Shops);
        vm.SelectedDistrictFilter=vm.DistrictFilters[0];Assert.HasCount(3,vm.Shops);
    }
    private sealed class DistrictService:IShopManagementService
    {
        internal Guid A=Guid.NewGuid(),B=Guid.NewGuid(),Empty=Guid.NewGuid();internal string Name="甲小区";
        public Task<List<ShopDistrictOption>> GetShopDistrictOptionsAsync(CancellationToken ct)=>Task.FromResult(new List<ShopDistrictOption>{new(A,Name,true),new(B,"乙小区",true),new(Empty,"空小区",true)});
        public Task<List<ManagedShop>> GetManagedShopsAsync(CancellationToken ct)=>Task.FromResult(new List<ManagedShop>{new(){Id=1,Name="甲店",CommunityDistrictId=A,CommunityDistrictName=Name},new(){Id=2,Name="乙店",CommunityDistrictId=B,CommunityDistrictName="乙小区"},new(){Id=3,Name="未归属店"}});
        public Task<ManagedShop> GetManagedShopAsync(int id,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ManagedShop> ChangeShopStatusAsync(int id,ChangeShopStatusRequest input,CancellationToken ct)=>throw new NotSupportedException();
    }
}
