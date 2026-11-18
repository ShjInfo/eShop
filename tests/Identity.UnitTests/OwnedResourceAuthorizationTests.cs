using System;
using System.Security.Claims;
using System.Threading.Tasks;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class OwnedResourceAuthorizationTests
{
    [TestMethod]
    public async Task OwnershipRequiresMatchingDatabaseResourceAndCurrentPermission()
    {
        using var services=new ServiceCollection().AddLogging().AddOwnedResourceAuthorization().BuildServiceProvider();
        var auth=services.GetRequiredService<IAuthorizationService>();var owner=Guid.NewGuid();
        ClaimsPrincipal User(Guid person,string role="ShopAdministrator",string scope="shops")=>new(new ClaimsIdentity(new[]{
            new Claim("sub","applicant"),new Claim("global_person_id",person.ToString()),new Claim(ClaimTypes.Role,"Registered"),
            new Claim(ClaimTypes.Role,role),new Claim("scope",scope)},"Bearer"));
        Assert.IsTrue((await auth.AuthorizeAsync(User(owner),new OwnedResource(owner),OwnershipRequirement.Shop)).Succeeded);
        Assert.IsFalse((await auth.AuthorizeAsync(User(Guid.NewGuid()),new OwnedResource(owner),OwnershipRequirement.Shop)).Succeeded);
        Assert.IsFalse((await auth.AuthorizeAsync(User(owner),new OwnedResource(owner,Active:false),OwnershipRequirement.Shop)).Succeeded);
        Assert.IsFalse((await auth.AuthorizeAsync(User(owner,"PlatformAdministrators"),new OwnedResource(owner),OwnershipRequirement.Shop)).Succeeded);
        Assert.IsFalse((await auth.AuthorizeAsync(User(owner,scope:"basket"),new OwnedResource(owner),OwnershipRequirement.Shop)).Succeeded);
        Assert.IsTrue((await auth.AuthorizeAsync(User(owner),new OwnedResource(ApplicantSubject:"applicant"),OwnershipRequirement.ApplicationOwner)).Succeeded);
        Assert.IsFalse((await auth.AuthorizeAsync(User(owner),new OwnedResource(ApplicantSubject:"other"),OwnershipRequirement.ApplicationOwner)).Succeeded);
    }
}
