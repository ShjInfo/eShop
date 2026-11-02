using eShop.ClientApp.Models.User;

namespace eShop.ClientApp.Services.Identity;

public interface IIdentityService
{
    Task<bool> SignInAsync();
    bool HasRegisteredAccountForMachine { get; }

    Task<bool> SignOutAsync();

    Task<UserInfo> GetUserInfoAsync();

    Task<string> GetAuthTokenAsync();
    Task<bool> SendHeartbeatAsync(string errorReport = null, CancellationToken cancellationToken = default);
}
