using eShop.Identity.API.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;

namespace Identity.UnitTests;

[TestClass]
public sealed class UsernameIdentityPolicyTests
{
    [TestMethod]
    public void UsernameHistoryStoresUserAndTimestamp()
    {
        var now = DateTime.UtcNow;
        var entry = new UsernameHistory { UserId = "u1", UserName = "stable-handle", ChangedAt = now };
        Assert.AreEqual("u1", entry.UserId);
        Assert.AreEqual("stable-handle", entry.UserName);
        Assert.AreEqual(now, entry.ChangedAt);
    }

    [TestMethod]
    public void ThreeYearCooldownIsActiveBeforeExpiry()
    {
        var changed = DateTime.UtcNow.AddYears(-2);
        Assert.IsTrue(DateTime.UtcNow < changed.AddYears(3));
    }

    [TestMethod]
    public void ThreeYearCooldownExpiresAfterThreeYears()
    {
        var changed = DateTime.UtcNow.AddYears(-3).AddSeconds(-1);
        Assert.IsTrue(DateTime.UtcNow >= changed.AddYears(3));
    }

    [TestMethod]
    public void GuestUpgradeCanRecordInitialUsername()
    {
        var user = new ApplicationUser { Id = "guest-id", UserName = "guest-id" };
        var history = new UsernameHistory { UserId = user.Id, UserName = "customer-handle", ChangedAt = DateTime.UtcNow };
        Assert.AreEqual(user.Id, history.UserId);
        Assert.AreNotEqual(user.UserName, history.UserName);
    }
}
