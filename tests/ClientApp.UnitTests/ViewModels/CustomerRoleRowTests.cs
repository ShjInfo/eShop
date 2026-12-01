using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class CustomerRoleRowTests
{
    [TestMethod]
    public async Task SuccessfulRoleSaveKeepsCaptainAppointmentAndUpdatesAllRoleCaptions()
    {
        var service=new RoleService();var row=new PlatformCustomerRowViewModel(new("alice",null,"alice","",true){Roles=["Registered","CommunityCaptains"]},service,()=>CancellationToken.None);
        await row.SaveRolesAsync(new(["Registered","ShopAdministrator"],["Registered"],"管理员认定"));
        Assert.AreEqual("注册客户、商家、小区团长",row.RolesText);Assert.IsTrue(service.Saved);
        Assert.IsTrue(row.Customer.Roles.Contains("Registered"));Assert.IsTrue(row.Customer.Roles.Contains("CommunityCaptains"));
    }
    [TestMethod]
    public async Task FailedSaveOrAccountCancellationCannotApplyNewRoles()
    {
        using var lifetime=new CancellationTokenSource();var service=new RoleService{Fail=true};
        var row=new PlatformCustomerRowViewModel(new("alice",null,"alice","",true){Roles=["Registered"]},service,()=>lifetime.Token);
        var input=new CustomerRolesChange(["Registered","ShopAdministrator"],["Registered"],"调整任职");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>row.SaveRolesAsync(input));Assert.AreEqual("注册客户",row.RolesText);
        service.Fail=false;service.Cancel=lifetime.Cancel;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(()=>row.SaveRolesAsync(input));Assert.AreEqual("注册客户",row.RolesText);
    }
    private sealed class RoleService:ICustomerManagementService
    {
        internal bool Saved,Fail;internal Action Cancel;
        public Task<PlatformCustomerPage> GetCustomersAsync(int page,int size,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CustomerStatusResult> ChangeCustomerStatusAsync(string id,CustomerStatusChange input,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CustomerRoleEditor> SaveCustomerRolesAsync(string id,CustomerRolesChange input,CancellationToken ct)
        {
            if(Fail)throw new InvalidOperationException("并发更新被拒绝");Saved=true;Cancel?.Invoke();
            return Task.FromResult(new CustomerRoleEditor(id,"alice",null,input.Roles,input.Roles,false,"角色已保存。"));
        }
    }
}
