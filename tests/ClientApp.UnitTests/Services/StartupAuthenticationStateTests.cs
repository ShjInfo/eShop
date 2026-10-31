using eShop.ClientApp.Services.Identity;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class StartupAuthenticationStateTests
{
    private static StartupRequest Request(StartupCredential? credential, StartupIntent intent = StartupIntent.Empty) => new(credential, "machine-001", intent);
    private static StartupCredential Credential() => new("access", "refresh", DateTimeOffset.UtcNow.AddHours(1));

    [TestMethod]
    public void NoCredentialCreatesLoggedInGuest()
    {
        var result = StartupAuthenticationState.Resolve(Request(null), false, false, false);
        Assert.AreEqual(StartupSessionState.LoggedIn, result.Session);
        Assert.AreEqual(StartupCustomerRole.Guest, result.Role);
        Assert.IsTrue(result.IsNewCustomer);
    }

    [TestMethod]
    public void MachineIdIsCarriedByStartupRequest() => Assert.AreEqual("machine-001", Request(null).MachineId);

    [TestMethod]
    public void ValidLoginRestoresRegisteredSession()
    {
        var result = StartupAuthenticationState.Resolve(Request(Credential(), StartupIntent.Login), true, true, false);
        Assert.AreEqual(StartupSessionState.LoggedIn, result.Session);
        Assert.AreEqual(StartupCustomerRole.Registered, result.Role);
    }

    [TestMethod]
    public void InvalidLoginReturnsLoginState()
    {
        var result = StartupAuthenticationState.Resolve(Request(Credential(), StartupIntent.Login), true, false, false);
        Assert.IsTrue(result.RequiresLogin);
        Assert.AreEqual(StartupSessionState.LoggedOut, result.Session);
    }

    [TestMethod]
    public void GuestRegistrationUpgradesToRegistered()
    {
        var result = StartupAuthenticationState.Resolve(Request(Credential(), StartupIntent.Register), true, false, true);
        Assert.AreEqual(StartupCustomerRole.Registered, result.Role);
        Assert.AreEqual(StartupSessionState.LoggedIn, result.Session);
    }

    [TestMethod]
    public void InvalidCredentialRequiresLoginOrRegistration()
    {
        var result = StartupAuthenticationState.Resolve(Request(Credential(), StartupIntent.Register), false, false, false);
        Assert.IsTrue(result.RequiresLogin);
        Assert.IsTrue(result.RequiresRegistration);
    }

    [TestMethod]
    public void ValidRegisteredCredentialWithEmptyIntentRestoresSession()
    {
        var result = StartupAuthenticationState.Resolve(Request(Credential()), true, false, false);
        Assert.AreEqual(StartupSessionState.LoggedIn, result.Session);
        Assert.AreEqual(StartupCustomerRole.Registered, result.Role);
        Assert.IsFalse(result.RequiresLogin);
    }

    [TestMethod]
    public void GuestRegisterFailureKeepsRegistrationPageRequired()
    {
        var result = StartupAuthenticationState.Resolve(Request(Credential(), StartupIntent.Register), true, false, false);
        Assert.IsTrue(result.RequiresRegistration);
        Assert.AreEqual(StartupCustomerRole.Guest, result.Role);
    }

    [TestMethod]
    public void EmptyIntentWithInvalidCredentialRequiresLogin()
    {
        var result = StartupAuthenticationState.Resolve(Request(Credential()), false, false, false);
        Assert.AreEqual(StartupSessionState.LoggedOut, result.Session);
        Assert.IsTrue(result.RequiresLogin);
    }
}
