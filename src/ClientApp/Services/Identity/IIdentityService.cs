using eShop.ClientApp.Models.User;

namespace eShop.ClientApp.Services.Identity;

public interface IIdentityService
{
    Task<bool> SignInAsync();
    Task<bool> SignInAsync(string userName, string password);
    Task<string> CompletePasswordResetAsync(eShop.ClientApp.Models.Shops.CompleteCustomerPasswordReset request)
        =>throw new NotSupportedException("密码恢复服务未配置。");
    Task<ContactCodeResult> RequestContactCodeAsync(ContactCodeRequest request,bool recovery)
        =>throw new NotSupportedException("联系方式验证码服务未配置。");
    Task<ContactCodeResult> RequestBindingCodeAsync(string channel)
        =>throw new NotSupportedException("联系方式验证码服务未配置。");
    Task<ContactVerificationResult> VerifyContactCodeAsync(VerifyContactCode request,bool authenticated=false)
        =>throw new NotSupportedException("联系方式验证码服务未配置。");
    Task<string> CompleteContactRecoveryAsync(CompleteContactRecovery request)
        =>throw new NotSupportedException("联系方式找回服务未配置。");
    bool RequiresSignIn => false;
    bool HasRegisteredAccountForMachine { get; }
    void MarkRegisteredAccountForMachine();

    Task<bool> SignOutAsync();

    Task<UserInfo> GetUserInfoAsync();
    Task RefreshSessionAsync();

    Task<string> GetAuthTokenAsync();
    Task<bool> SendHeartbeatAsync(string errorReport = null, CancellationToken cancellationToken = default);
}
