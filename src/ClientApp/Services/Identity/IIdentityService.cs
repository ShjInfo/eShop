using eShop.ClientApp.Models.User;

namespace eShop.ClientApp.Services.Identity;

public interface IIdentityService
{
    Task<bool> SignInAsync();
    Task<bool> SignInAsync(string userName, string password);
    bool HasRegisteredAccountForMachine { get; }
    void MarkRegisteredAccountForMachine();

    Task<bool> SignOutAsync();

    Task<UserInfo> GetUserInfoAsync();

    Task<string> GetAuthTokenAsync();
    Task<bool> SendHeartbeatAsync(string errorReport = null, CancellationToken cancellationToken = default);
}
