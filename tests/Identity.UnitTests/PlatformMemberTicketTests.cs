using System;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using eShop.Identity.API.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
[DoNotParallelize]
public sealed class PlatformMemberTicketTests
{
    [TestMethod]
    public void ServiceCredentialIsSeparatedAndMemberCodesAreRedacted()
    {
        var empty=new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        Assert.IsNull(eShop.ServiceDefaults.PosCustomerServiceCredential.Get(empty));
        var root=new string('x',64);
        var configured=new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new System.Collections.Generic.Dictionary<string,string>{{"Identity:IntrospectionSecret",root}}).Build();
        Assert.AreNotEqual(root,eShop.ServiceDefaults.PosCustomerServiceCredential.Get(configured));
        var code="P-"+new string('A',32);Assert.IsFalse(eShop.ServiceDefaults.LogPrivacy.Redact("code="+code).Contains(code,StringComparison.Ordinal));
    }

    [TestMethod]
    public void PlatformPresentationIsShortLivedAndOwnInboxOnly()
    {
        var now=DateTimeOffset.UtcNow;var person=Guid.NewGuid();
        var principal=new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub","fixture"),new Claim("security_stamp","one")],"fixture"));
        var state=PlatformMemberTickets.Issue(person,principal,now);
        Assert.IsTrue(state.Code.StartsWith("P-",StringComparison.Ordinal));Assert.AreEqual(person,PlatformMemberTickets.Resolve(state.Code,now)!.Person);
        var key=Guid.NewGuid();Assert.IsTrue(PlatformMemberTickets.Notify(state.Code,1,key,now.AddMinutes(10),now));
        Assert.AreEqual(key,PlatformMemberTickets.Read(person,now).Checkouts[0].CheckoutKey);
        Assert.AreEqual(0,PlatformMemberTickets.Read(Guid.NewGuid(),now).Checkouts.Length);
        Assert.IsNull(PlatformMemberTickets.Resolve(state.Code,now.AddMinutes(5)));
        Assert.AreEqual(1,PlatformMemberTickets.Read(person,now.AddMinutes(6)).Checkouts.Length);
        Assert.AreEqual(0,PlatformMemberTickets.Read(person,now.AddMinutes(11)).Checkouts.Length);
    }

    [TestMethod]
    public void ChangedSessionReplacesCodeAndMalformedNoticesAreRejected()
    {
        var now=DateTimeOffset.UtcNow;var person=Guid.NewGuid();
        ClaimsPrincipal Principal(string stamp)=>new(new ClaimsIdentity([new Claim("security_stamp",stamp)],"fixture"));
        var before=PlatformMemberTickets.Issue(person,Principal("old"),now);
        var after=PlatformMemberTickets.Issue(person,Principal("new"),now);
        Assert.AreNotEqual(before.Code,after.Code);Assert.IsNull(PlatformMemberTickets.Resolve(before.Code,now));
        Assert.IsFalse(PlatformMemberTickets.Notify(after.Code,0,Guid.NewGuid(),now.AddMinutes(10),now));
        Assert.IsFalse(PlatformMemberTickets.Notify(after.Code,1,Guid.Empty,now.AddMinutes(10),now));
        Assert.IsNull(PlatformMemberTickets.Resolve("P-"+new string('0',32),now));
    }
}
