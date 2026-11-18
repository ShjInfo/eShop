using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.RequestProvider;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ContactRecoveryViewModelTests
{
    [TestMethod]
    public async Task RecoveryUsesTheChosenChannelAndReturnsToLoginWithoutSigningIn()
    {
        var identity=new ContactIdentity();
        var vm=new LoginViewModel(null!,new Environment(identity),new MockNavigationService(),new MockSettingsService());
        vm.ToggleContactRecoveryCommand.Execute(null);vm.RecoveryChannelIndex=1;vm.RecoveryContact="13800138000";
        await vm.SendRecoveryCodeCommand.ExecuteAsync(null);
        Assert.AreEqual("sms",identity.Request!.Channel);
        vm.ContactRecoveryCode="12345678";vm.RecoveryPassword=vm.RecoveryConfirmPassword="ContactNew123$";
        await vm.CompleteContactRecoveryCommand.ExecuteAsync(null);
        Assert.IsNotNull(identity.Completed);Assert.IsFalse(vm.IsRecoveringPassword);
        Assert.AreEqual("",vm.ContactRecoveryCode);Assert.AreEqual("",vm.RecoveryPassword);Assert.AreEqual(0,identity.SignIns);
    }

    [TestMethod]
    public async Task ChangingTheRecoveryContactInvalidatesThePreviousChallenge()
    {
        var identity=new ContactIdentity();
        var vm=new LoginViewModel(null!,new Environment(identity),new MockNavigationService(),new MockSettingsService());
        vm.ToggleContactRecoveryCommand.Execute(null);vm.RecoveryContact="original@example.test";
        await vm.SendRecoveryCodeCommand.ExecuteAsync(null);vm.RecoveryContact="other@example.test";
        vm.ContactRecoveryCode="12345678";vm.RecoveryPassword=vm.RecoveryConfirmPassword="ContactNew123$";
        await vm.CompleteContactRecoveryCommand.ExecuteAsync(null);
        Assert.IsNull(identity.Completed);Assert.IsTrue(vm.IsContactRecovery);
    }

    [TestMethod]
    public async Task RegistrationVerifiesBothContactsAndRetainsProofsAcrossARegistrationRetry()
    {
        var identity=new ContactIdentity();var requests=new RegistrationRequests{Fail=true};
        var vm=new RegistrationViewModel(requests,new MockSettingsService(),new MockNavigationService(),new UserFeedbackService(),new MockDialogService(),new Environment(identity))
        {UserName="customer",Password="Pass123$",ConfirmPassword="Pass123$",Email="customer@example.test",PhoneNumber="13800138000"};
        await vm.SendEmailCodeCommand.ExecuteAsync(null);await vm.SendPhoneCodeCommand.ExecuteAsync(null);
        vm.EmailCode=vm.PhoneCode="12345678";
        await vm.RegisterCommand.ExecuteAsync(null);
        Assert.AreEqual(2,identity.Verifications);Assert.AreEqual("customer@example.test",requests.Last!.Email);
        Assert.IsFalse(string.IsNullOrWhiteSpace(requests.Last.EmailVerificationToken));Assert.IsFalse(string.IsNullOrWhiteSpace(requests.Last.PhoneVerificationToken));
        requests.Fail=false;await vm.RegisterCommand.ExecuteAsync(null);
        Assert.AreEqual(2,identity.Verifications,"已验证的联系凭据应保留到注册提交，不能再次消费同一验证码。");
        vm.ResetForm();Assert.AreEqual("",vm.Email);Assert.AreEqual("",vm.PhoneCode);
    }

    [TestMethod]
    public async Task RegistrationWithAnUnverifiedContactIsNotSubmitted()
    {
        var identity=new ContactIdentity();var requests=new RegistrationRequests();
        var vm=new RegistrationViewModel(requests,new MockSettingsService(),new MockNavigationService(),new UserFeedbackService(),new MockDialogService(),new Environment(identity))
        {UserName="customer",Password="Pass123$",ConfirmPassword="Pass123$",Email="customer@example.test"};
        await vm.RegisterCommand.ExecuteAsync(null);Assert.IsNull(requests.Last);Assert.IsFalse(vm.IsBusy);
    }

    private sealed class Environment(IIdentityService identity):IAppEnvironmentService
    {
        public IIdentityService IdentityService=>identity;
        public IBasketService BasketService=>throw new NotSupportedException();
        public ICatalogService CatalogService=>throw new NotSupportedException();
        public IOrderService OrderService=>throw new NotSupportedException();
        public void UpdateDependencies(bool useMockServices){}
    }
    private sealed class ContactIdentity:IdentityMockService,IIdentityService
    {
        public ContactCodeRequest? Request{get;private set;}
        public CompleteContactRecovery? Completed{get;private set;}
        public int Verifications{get;private set;}
        public int SignIns{get;private set;}
        public Task<ContactCodeResult> RequestContactCodeAsync(ContactCodeRequest request,bool recovery)
        {Request=request;return Task.FromResult(new ContactCodeResult(Guid.NewGuid(),"发送请求已受理。",600));}
        public Task<ContactVerificationResult> VerifyContactCodeAsync(VerifyContactCode request,bool authenticated=false)
        {Verifications++;return Task.FromResult(new ContactVerificationResult("proof-"+request.ChallengeId,"已验证"));}
        public Task<string> CompleteContactRecoveryAsync(CompleteContactRecovery request)
        {Completed=request;return Task.FromResult("密码已设置，请重新登录。");}
        public new Task<bool> SignInAsync(string name,string password){SignIns++;return Task.FromResult(false);}
    }
    private sealed class RegistrationRequests:IRequestProvider
    {
        public RegisterRequest? Last{get;private set;}
        public bool Fail{get;set;}
        public Task<TResponse> PostAsync<TRequest,TResponse>(string uri,TRequest data,string token="",string header="")
        {Last=(RegisterRequest)(object)data!;if(Fail)throw new HttpRequestException();return Task.FromResult((TResponse)(object)new RegisterResponse("注册成功","subject"));}
        public Task<T> GetAsync<T>(string uri,string token="")=>throw new NotSupportedException();
        public Task<bool> PostAsync<T>(string uri,T data,string token="",string header="")=>throw new NotSupportedException();
        public Task<T> PostAsync<T>(string uri,string data,string clientId,string clientSecret)=>throw new NotSupportedException();
        public Task<T> PutAsync<T>(string uri,T data,string token="",string header="")=>throw new NotSupportedException();
        public Task<T> PutStreamAsync<T>(string uri,Stream content,string contentType,IDictionary<string,string> headers=null!,string token="")=>throw new NotSupportedException();
        public Task DeleteAsync(string uri,string token="")=>throw new NotSupportedException();
    }
}
