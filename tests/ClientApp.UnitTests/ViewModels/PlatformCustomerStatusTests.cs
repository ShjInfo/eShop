using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class PlatformCustomerStatusTests
{
    [TestMethod]
    public async Task SelectionShowsReasonButDoesNotPersistUntilReasonAndSubmit()
    {
        var service=new CustomerService();
        var vm=new PlatformCustomerRowViewModel(new("subject",null,"customer","",true),service,()=>CancellationToken.None);
        vm.SelectedStatusIndex=1;
        Assert.IsTrue(vm.HasStatusChange);Assert.IsFalse(vm.CanSaveStatus);
        vm.StatusReason="   ";await vm.SaveStatusCommand.ExecuteAsync(null);
        Assert.IsNull(service.Request);Assert.IsTrue(vm.Customer.Active);
        vm.StatusReason="  违反平台规则，暂停使用  ";
        Assert.IsTrue(vm.CanSaveStatus);await vm.SaveStatusCommand.ExecuteAsync(null);
        Assert.IsNotNull(service.Request);Assert.AreEqual("违反平台规则，暂停使用",service.Request.Reason);
        Assert.IsTrue(service.Request.ExpectedActive);Assert.IsFalse(service.Request.Active);
        Assert.IsFalse(vm.Customer.Active);Assert.IsFalse(vm.HasStatusChange);Assert.AreEqual("",vm.StatusReason);
    }

    [TestMethod]
    public async Task UncertainFailureKeepsDraftAndReusesOperationIdForRetry()
    {
        var service=new CustomerService{Fail=true};
        var vm=new PlatformCustomerRowViewModel(new("subject",null,"customer","",true),service,()=>CancellationToken.None);
        vm.SelectedStatusIndex=1;vm.StatusReason="核实账户异常";
        await vm.SaveStatusCommand.ExecuteAsync(null);var operation=service.Request!.OperationId;
        Assert.IsTrue(vm.Customer.Active);Assert.IsTrue(vm.HasStatusChange);Assert.AreEqual("核实账户异常",vm.StatusReason);
        service.Fail=false;await vm.SaveStatusCommand.ExecuteAsync(null);
        Assert.AreEqual(operation,service.Request!.OperationId);Assert.IsFalse(vm.Customer.Active);
    }

    [TestMethod]
    public void CancelRestoresSavedStatusAndBuiltinAdministratorCannotChange()
    {
        var service=new CustomerService();var vm=new PlatformCustomerRowViewModel(new("subject",null,"customer","",true),service,()=>CancellationToken.None);
        vm.SelectedStatusIndex=1;vm.StatusReason="取消操作";vm.CancelStatusChangeCommand.Execute(null);
        Assert.AreEqual(0,vm.SelectedStatusIndex);Assert.IsFalse(vm.HasStatusChange);Assert.AreEqual("",vm.StatusReason);
        var admin=new PlatformCustomerRowViewModel(new("admin-id",null,"admin","",true),service,()=>CancellationToken.None);
        admin.SelectedStatusIndex=1;admin.StatusReason="测试";
        Assert.IsFalse(admin.CanEditStatus);Assert.IsFalse(admin.CanSaveStatus);Assert.IsFalse(admin.HasStatusChange);
    }

    private sealed class CustomerService:ICustomerManagementService
    {
        public CustomerStatusChange? Request{get;private set;}
        public bool Fail{get;set;}
        public Task<PlatformCustomerPage> GetCustomersAsync(int page,int pageSize,CancellationToken ct)=>Task.FromResult(new PlatformCustomerPage([],0,1,pageSize));
        public Task<CustomerStatusResult> ChangeCustomerStatusAsync(string userId,CustomerStatusChange request,CancellationToken ct)
        {
            Request=request;if(Fail)throw new HttpRequestException();
            return Task.FromResult(new CustomerStatusResult(userId,request.Active,true,request.Active?null:DateTimeOffset.MaxValue,0,1,"已保存"));
        }
    }
}
