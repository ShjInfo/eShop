using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class CustomerPasswordResetTests
{
    [TestMethod]
    [DataRow("")]
    [DataRow("  \t\r\n ")]
    public async Task MissingReasonDoesNotSubmitAReset(string reason)
    {
        var service=new CustomerService();var row=Row("customer",["Registered"],service);
        Assert.IsNull(await row.ResetPasswordAsync(new("admin-password",reason)));
        Assert.AreEqual(0,service.Calls);Assert.Contains("原因",row.StatusMessage);
    }

    [TestMethod]
    public async Task TooLongReasonDoesNotSubmitAndValidReasonIsTrimmed()
    {
        var service=new CustomerService();var row=Row("customer",["Registered"],service);
        Assert.IsNull(await row.ResetPasswordAsync(new("admin-password",new string('理',2001))));
        Assert.AreEqual(0,service.Calls);
        Assert.IsNotNull(await row.ResetPasswordAsync(new("admin-password","  客户遗失密码，已核实身份  ")));
        Assert.AreEqual("客户遗失密码，已核实身份",service.Reason);
    }
    [TestMethod]
    public async Task ResetUsesSelectedCustomerAndDoesNotRetainTheResetCodeInTheRow()
    {
        var service=new CustomerService();
        var row=Row("customer",["Registered"],service);
        var result=await row.ResetPasswordAsync(new("admin-password","已核实客户身份"));
        Assert.AreEqual("subject",service.UserId);Assert.AreEqual("single-use-code",result.ResetCode);
        Assert.IsFalse(row.StatusMessage.Contains(result.ResetCode,StringComparison.Ordinal));
        Assert.IsTrue(row.CanResetPassword);
    }

    [TestMethod]
    public async Task PrivilegedAndGuestAccountsCannotStartCustomerPasswordReset()
    {
        var service=new CustomerService();
        foreach(var row in new[]{Row("admin",["Registered"],service),Row("other-admin",["Registered","PlatformAdministrators"],service),Row("guest",["Guests"],service)})
        {
            Assert.IsFalse(row.CanResetPassword);
            Assert.IsNull(await row.ResetPasswordAsync(new("admin-password","理由")));
        }
        Assert.IsNull(service.UserId);
    }

    [TestMethod]
    public async Task PendingResetDisablesDuplicateSubmissionAndStatusChanges()
    {
        var service=new CustomerService{Wait=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        var row=Row("customer",["Registered"],service);
        var first=row.ResetPasswordAsync(new("admin-password","理由"));
        Assert.IsFalse(row.CanResetPassword);Assert.IsFalse(row.StatusPickerEnabled);
        Assert.IsNull(await row.ResetPasswordAsync(new("admin-password","理由")));
        service.Wait.SetResult(new("subject","single-use-code",DateTime.UtcNow.AddMinutes(30),"已复位"));
        await first;Assert.AreEqual(1,service.Calls);Assert.IsTrue(row.CanResetPassword);
    }

    private static PlatformCustomerRowViewModel Row(string name,string[] roles,CustomerService service)
        =>new(new("subject",null,name,"",true){Roles=roles},service,()=>CancellationToken.None);
    private sealed class CustomerService:ICustomerManagementService
    {
        public string? UserId{get;private set;}
        public int Calls{get;private set;}
        public string? Reason{get;private set;}
        public TaskCompletionSource<CustomerPasswordResetResult>? Wait{get;set;}
        public Task<PlatformCustomerPage> GetCustomersAsync(int page,int pageSize,CancellationToken ct)=>Task.FromResult(new PlatformCustomerPage([],0,1,pageSize));
        public Task<CustomerStatusResult> ChangeCustomerStatusAsync(string id,CustomerStatusChange request,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CustomerPasswordResetResult> ResetCustomerPasswordAsync(string id,CustomerPasswordResetAuthorization request,CancellationToken ct)
        {UserId=id;Reason=request.Reason;Calls++;return Wait?.Task??Task.FromResult(new CustomerPasswordResetResult(id,"single-use-code",DateTime.UtcNow.AddMinutes(30),"已复位"));}
    }
}
