using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class PlatformActivityListTests
{
    [TestMethod]
    public async Task PagingFailureKeepsCurrentRowsAndRefreshResetsToFirstPage()
    {
        var service=new ActivityService();var vm=new PlatformActivityListViewModel(service,null!);
        await vm.InitializeAsync();Assert.AreEqual(1,vm.Page);Assert.IsTrue(vm.CanNext);Assert.IsFalse(vm.CanPrevious);
        await vm.NextCommand.ExecuteAsync(null);Assert.AreEqual(2,vm.Page);Assert.AreEqual(2,vm.Activities.Single().Id);
        service.Fail=true;await vm.PreviousCommand.ExecuteAsync(null);
        Assert.AreEqual(2,vm.Page);Assert.AreEqual(2,vm.Activities.Single().Id);Assert.IsFalse(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        service.Fail=false;await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual(1,vm.Page);Assert.AreEqual(1,vm.Activities.Single().Id);
    }
    [TestMethod]
    public async Task EmptyAndCancelledPageCanBeOpenedAgain()
    {
        var service=new ActivityService{Total=0};var vm=new PlatformActivityListViewModel(service,null!);
        await vm.InitializeAsync();Assert.IsTrue(vm.ShowEmpty);Assert.IsFalse(vm.CanNext);Assert.IsFalse(vm.CanPrevious);
        vm.Stop();service.Total=51;await vm.InitializeAsync();Assert.IsFalse(vm.ShowEmpty);Assert.IsTrue(vm.CanNext);
    }
    private sealed class ActivityService:IPlatformActivityService
    {
        public bool Fail;public int Total=51;
        public Task<PlatformActivityPage> GetActivitiesAsync(int page,int pageSize,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();if(Fail)throw new HttpRequestException("offline");
            List<PlatformActivityRow> rows=Total==0?[]:[new(page,1,"Customer.StatusChanged","客户状态变更","operator","管理员",
                "说明",DateTime.UtcNow,Guid.NewGuid(),"customer","客户",null,true,false,"理由")];
            return Task.FromResult(new PlatformActivityPage(rows,Total,page,pageSize));
        }
    }
}
