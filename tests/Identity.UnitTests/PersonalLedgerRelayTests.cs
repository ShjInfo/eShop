using eShop.Identity.API.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class PersonalLedgerRelayTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestMethod]
    public void CiphertextExpiresAfterOneHourAndIsIsolatedByAccountAndRoom()
    {
        var clock = new Clock(); var cache = new LedgerRelayCache(clock, new());
        Assert.IsTrue(cache.Put("a", "room", "one", new byte[64]));
        Assert.HasCount(1, cache.Read("a", "room", "two"));
        Assert.IsEmpty(cache.Read("b", "room", "two"));
        Assert.IsEmpty(cache.Read("a", "other-room", "two"));
        clock.Now += TimeSpan.FromMinutes(59);
        Assert.HasCount(1, cache.Read("a", "room", "two"));
        clock.Now += TimeSpan.FromMinutes(1); cache.Sweep();
        Assert.IsEmpty(cache.Read("a", "room", "two"));
        Assert.AreEqual(0L, cache.CachedBytes);
    }

    [TestMethod]
    public void HardCapacityEvictsOldestAndAccountAndPacketLimitsRejectExcess()
    {
        var clock = new Clock();
        var cache = new LedgerRelayCache(clock, new() { MaxCacheBytes = 128, MaxAccountCacheBytes = 64 });
        Assert.IsTrue(cache.Put("a", "room", "one", new byte[64])); clock.Now += TimeSpan.FromSeconds(1);
        Assert.IsTrue(cache.Put("b", "room", "one", new byte[64])); clock.Now += TimeSpan.FromSeconds(1);
        Assert.IsTrue(cache.Put("c", "room", "one", new byte[64]));
        Assert.AreEqual(128L, cache.CachedBytes);
        Assert.IsEmpty(cache.Read("a", "room", "two"));
        Assert.IsTrue(cache.Put("b", "room", "two", new byte[33]));
        Assert.IsEmpty(cache.Read("b", "room", "two")); // Prior packet was evicted under the account quota.
        Assert.IsFalse(cache.Put("d", "room", "one", new byte[LedgerRelayCache.MaxPacketBytes + 1]));
        Assert.AreEqual(97L, cache.CachedBytes);
        Assert.ThrowsExactly<InvalidOperationException>(() => new LedgerRelayCache(clock, new() { MaxCacheBytes = 501L * 1024 * 1024 }));
    }
}
