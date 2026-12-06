using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using Microsoft.Maui.Storage;

namespace ClientApp.UnitTests;

[TestClass]
public sealed class TradeReminderPreferencesTests
{
    [TestMethod]
    public void OptInIsScopedToAccountAndBackend()
    {
        var store = new FakePreferences();
        var preferences = new TradeReminderPreferences(store);
        var alice = Scope("alice", "https://identity-a");
        var bob = Scope("bob", "https://identity-a");
        var aliceOtherBackend = Scope("alice", "https://identity-b");

        Assert.IsFalse(preferences.Enabled(alice));

        preferences.SetEnabled(alice, true);
        Assert.IsTrue(preferences.Enabled(alice));
        Assert.IsFalse(preferences.Enabled(bob));
        Assert.IsFalse(preferences.Enabled(aliceOtherBackend));

        preferences.SetEnabled(alice, false);
        Assert.IsFalse(preferences.Enabled(alice));
    }

    [TestMethod]
    public void GuestCannotPersistOptIn()
    {
        var store = new FakePreferences();
        var preferences = new TradeReminderPreferences(store);
        var guest = new CustomerContext.Scope(
            new CustomerContext.Backend("https://identity", "https://catalog", "https://basket", "https://orders", false),
            null, false, 0);

        preferences.SetEnabled(guest, true);

        Assert.IsFalse(preferences.Enabled(guest));
        Assert.AreEqual(0, store.Count);
    }

    private static CustomerContext.Scope Scope(string user, string identity) =>
        new(new CustomerContext.Backend(identity, "https://catalog", "https://basket", "https://orders", false),
            user, true, 0);

    private sealed class FakePreferences : IPreferences
    {
        private readonly Dictionary<string, object?> _values = [];
        internal int Count => _values.Count;

        public bool ContainsKey(string key, string? sharedName = null) => _values.ContainsKey(key);

        public void Remove(string key, string? sharedName = null) => _values.Remove(key);

        public void Clear(string? sharedName = null) => _values.Clear();

        public void Set<T>(string key, T value, string? sharedName = null) => _values[key] = value;

        public T Get<T>(string key, T defaultValue, string? sharedName = null) =>
            _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
    }
}
