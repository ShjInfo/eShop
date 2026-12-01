using System.Text.Json.Nodes;
using eShop.PlatformAdmin.API;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class CustomerMultipleRoleTests
{
    [TestMethod]
    public void AppointmentAddsCaptainWithoutReplacingBaseOrOtherRolesAndRevocationRemovesIt()
    {
        var person=Guid.NewGuid();
        var items=new JsonArray(new JsonObject { ["personGuid"]=person.ToString(),
            ["roles"]=new JsonArray("Registered","ShopAdministrators","Registered","CommunityCaptains") });
        IdentityCustomerDirectory.MergeCaptainRoles(items,new HashSet<Guid>{person});
        CollectionAssert.AreEqual(new[]{"Registered","ShopAdministrators","CommunityCaptains"},
            items[0]!["roles"]!.AsArray().Select(r=>r!.GetValue<string>()).ToArray());
        IdentityCustomerDirectory.MergeCaptainRoles(items,new HashSet<Guid>());
        CollectionAssert.AreEqual(new[]{"Registered","ShopAdministrators"},
            items[0]!["roles"]!.AsArray().Select(r=>r!.GetValue<string>()).ToArray());
    }
    [TestMethod]
    public void UnrelatedPersonAndGuestCannotAcquireCaptainRole()
    {
        var person=Guid.NewGuid();
        var items=new JsonArray(
            new JsonObject { ["personGuid"]=Guid.NewGuid().ToString(),["roles"]=new JsonArray("Registered") },
            new JsonObject { ["personGuid"]=person.ToString(),["roles"]=new JsonArray("Guests") });
        IdentityCustomerDirectory.MergeCaptainRoles(items,new HashSet<Guid>{person});
        Assert.AreEqual("Registered",items[0]!["roles"]![0]!.GetValue<string>());
        Assert.AreEqual("Guests",items[1]!["roles"]![0]!.GetValue<string>());
        Assert.AreEqual(1,items[0]!["roles"]!.AsArray().Count);
        Assert.AreEqual(1,items[1]!["roles"]!.AsArray().Count);
    }
}
