using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class PlatformLogListTests
{
    [TestMethod]
    public async Task PageFailureRetainsRowsAndRefreshCanDisplayEmptyLog()
    {
        var service=new LogService();var vm=new PlatformLogListViewModel(service,null!);
        await vm.InitializeAsync();Assert.IsTrue(vm.CanNext);Assert.IsFalse(vm.CanPrevious);
        Assert.AreEqual("未知（99）",vm.Logs.Single().LevelText);Assert.AreEqual("—",vm.Logs.Single().UserText);
        await vm.NextCommand.ExecuteAsync(null);Assert.AreEqual(2,vm.Page);Assert.IsFalse(vm.CanNext);
        service.Fail=true;await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual(2,vm.Page);
        Assert.HasCount(1,vm.Logs);Assert.IsFalse(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        service.Fail=false;service.Empty=true;await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual(1,vm.Page);Assert.IsTrue(vm.ShowEmpty);Assert.IsEmpty(vm.Logs);Assert.IsFalse(vm.CanNext);
    }
    private sealed class LogService:IPlatformLogService
    {
        public bool Fail;public bool Empty;
        public Task<PlatformLogPage> GetLogsAsync(int page,int pageSize,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();if(Fail)throw new HttpRequestException("offline");
            List<PlatformLogRow> rows=Empty?[]:[new(page,99,"简要信息","完整信息","127.0.0.1",null!,null!,"/test","/from",DateTime.UtcNow)];
            return Task.FromResult(new PlatformLogPage(rows,Empty?0:51,page,pageSize));
        }
    }
}
