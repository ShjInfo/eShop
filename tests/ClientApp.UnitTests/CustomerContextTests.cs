using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Identity;

namespace ClientApp.UnitTests;

[TestClass]
public class CustomerContextTests
{
    [TestMethod]
    public void FirstGuestHeaderPreservesPublicNearbySnapshot()
    {
        var context = new CustomerContext(new MockSettingsService());
        var scope = context.Current.Scope;
        var snapshot = new CustomerContext.NearbySnapshot(new(36.8, 121.7), context.NearbyRadiusMeters, 0, []);
        context.SetNearby(scope, snapshot);

        Assert.IsTrue(context.TrySetIdentity(scope, new UserInfo { UserId = "public-guest", Roles = ["Guests"] }));
        Assert.AreEqual(scope, context.Current.Scope);
        Assert.AreSame(snapshot, context.Nearby);
        Assert.IsFalse(context.Current.Scope.IsAuthenticated);

        context.TrySetIdentity(scope, new UserInfo { UserId = "buyer", PreferredUsername = "buyer" });
        Assert.IsNull(context.Nearby);
        Assert.IsFalse(context.IsCurrent(scope));
    }

    [TestMethod]
    public void SwitchingAwayAndBackRejectsOldAccountResults()
    {
        var context = new CustomerContext(new MockSettingsService());
        context.TrySetIdentity(context.Current.Scope, new UserInfo { UserId = "alice", PreferredUsername = "alice", Name = "Alice" });
        var firstSession = context.Current.Scope;
        Assert.IsTrue(context.TrySetUnreadCount(firstSession, 4));
        Assert.IsTrue(context.TrySetBasketCount(firstSession, null, 8));

        context.TrySetIdentity(firstSession, new UserInfo { UserId = "bob", PreferredUsername = "bob", Name = "Bob" });
        Assert.AreEqual("Bob", context.Current.Name);
        Assert.AreEqual(0, context.GetBasketCount(null));
        Assert.AreEqual(0, context.Current.UnreadCount);

        context.TrySetIdentity(context.Current.Scope, new UserInfo { UserId = "alice", PreferredUsername = "alice", Name = "Alice" });
        Assert.IsFalse(context.TrySetUnreadCount(firstSession, 9));
        Assert.IsFalse(context.TrySetBasketCount(firstSession, null, 9));
        Assert.AreEqual(0, context.Current.UnreadCount);
        Assert.AreEqual(0, context.GetBasketCount(null));
    }

    [TestMethod]
    public void StoreBasketsAreSeparateAndLogoutClearsAllCounts()
    {
        var context = new CustomerContext(new MockSettingsService());
        context.TrySetIdentity(context.Current.Scope, new UserInfo { UserId = "alice", PreferredUsername = "alice", Roles = ["Admin"] });
        var session = context.Current.Scope;
        context.TrySetBasketCount(session, null, 1);
        context.TrySetBasketCount(session, 42, 2);

        Assert.AreEqual(2, context.GetBasketCount(null));
        Assert.AreEqual(2, context.GetBasketCount(42));
        Assert.AreEqual(0, context.GetBasketCount(43));
        context.Clear();
        Assert.IsFalse(context.Current.Scope.IsAuthenticated);
        Assert.IsEmpty(context.Current.Roles);
        Assert.AreEqual(0, context.GetBasketCount(42));
        Assert.IsFalse(context.TrySetBasketCount(session, 42, 3));
    }

    [TestMethod]
    public void ChangingBackendDoesNotReuseThePreviousCustomer()
    {
        var settings = new MockSettingsService { GatewayCatalogEndpointBase = "https://catalog.example" };
        var context = new CustomerContext(settings);
        context.TrySetIdentity(context.Current.Scope, new UserInfo { UserId = "alice", PreferredUsername = "alice" });
        var session = context.Current.Scope;
        settings.GatewayCatalogEndpointBase += "/";
        Assert.AreEqual(session, context.Current.Scope);

        settings.GatewayCatalogEndpointBase = "https://other.example";
        Assert.IsNull(context.Current.Scope.UserId);
        Assert.IsFalse(context.TrySetIdentity(session, new UserInfo { UserId = "alice", PreferredUsername = "alice" }));
        Assert.IsFalse(context.TrySetUnreadCount(session, 10));
    }
}
