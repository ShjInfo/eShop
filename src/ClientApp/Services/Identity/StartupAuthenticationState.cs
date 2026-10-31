#nullable enable
namespace eShop.ClientApp.Services.Identity;

public enum StartupIntent { Empty, Login, Register }
public enum StartupCustomerRole { Guest, Registered }
public enum StartupSessionState { LoggedOut, LoggedIn }
public sealed record StartupCredential(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);
public sealed record StartupRequest(StartupCredential? Credential, string MachineId, StartupIntent Intent, string? UserName = null, string? Password = null);
public sealed record StartupResult(StartupSessionState Session, StartupCustomerRole Role, bool IsNewCustomer, bool RequiresLogin, bool RequiresRegistration, string? AccessToken);

public static class StartupAuthenticationState
{
    public static StartupResult Resolve(StartupRequest request, bool credentialValid, bool loginValid, bool registrationSucceeded)
    {
        if (request.Credential is null)
            return new(StartupSessionState.LoggedIn, StartupCustomerRole.Guest, true, false, false, "guest-token");
        if (request.Intent == StartupIntent.Login)
            return loginValid ? new(StartupSessionState.LoggedIn, StartupCustomerRole.Registered, false, false, false, request.Credential.AccessToken) : new(StartupSessionState.LoggedOut, StartupCustomerRole.Guest, false, true, false, null);
        if (request.Intent == StartupIntent.Register && registrationSucceeded)
            return new(StartupSessionState.LoggedIn, StartupCustomerRole.Registered, false, false, false, request.Credential.AccessToken);
        if (!credentialValid)
            return new(StartupSessionState.LoggedOut, StartupCustomerRole.Guest, false, true, request.Intent == StartupIntent.Register, null);
        return new(StartupSessionState.LoggedIn, request.Intent == StartupIntent.Register ? StartupCustomerRole.Guest : StartupCustomerRole.Registered, false, false, request.Intent == StartupIntent.Register, request.Credential.AccessToken);
    }
}
