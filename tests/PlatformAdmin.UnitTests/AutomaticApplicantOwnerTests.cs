using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task AutomaticOwnerUsesResolvedIdentityAndNeverClaimsLegacyPersonByUsername()
    {
        var subject="automatic-owner-"+Guid.NewGuid();var person=Guid.NewGuid();var name="customer-"+Guid.NewGuid();
        await using var connection=new NpgsqlConnection(ConnectionString);var legacy=await OwnerAsync();
        await connection.ExecuteAsync("UPDATE dbo.Person SET Username=@name WHERE PersonGuid=@legacy;",new{name,legacy});
        var application=await Repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None);
        var first=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(person),"通过"),true,CancellationToken.None,new(person,name));
        Assert.AreEqual(person,first.OwnerGlobalPersonId);
        Assert.AreEqual(1,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Person WHERE PersonGuid=@person AND Username=@name;",new{person,name}));
        Assert.AreEqual(0,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.PersonRoles r JOIN dbo.Person p ON p.Id=r.Person_Id WHERE p.PersonGuid=@legacy;",new{legacy}));
        await Repository.CompleteApplicationAuthorizationAsync(first.Id,CancellationToken.None);
        var retry=await Repository.ReviewApplicationAsync(first.Id,Guid.NewGuid(),new(Shop(person),"通过"),true,CancellationToken.None,new(person,name));
        Assert.AreEqual(first.ShopId,retry.ShopId);
        var second=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None));
        Assert.AreEqual(409,second.StatusCode);
        Assert.AreEqual(1,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Person WHERE PersonGuid=@person;",new{person}));
        Assert.AreEqual(1,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.PersonRoles r JOIN dbo.Person p ON p.Id=r.Person_Id JOIN dbo.CustomerRole role ON role.Id=r.CustomerRole_Id WHERE p.PersonGuid=@person AND role.SystemName='ShopAdministrators';",new{person}));
    }
    [TestMethod]
    public async Task AutomaticOwnerCannotReactivateDisabledPersonAndCreationRollsBackOnRegistrationFailure()
    {
        var disabled=await OwnerAsync();await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("UPDATE dbo.Person SET Active=false WHERE PersonGuid=@disabled;",new{disabled});
        var application=await Repository.SubmitApplicationAsync("auto-disabled-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(disabled),"通过"),true,CancellationToken.None,new(disabled,"disabled-owner")));
        Assert.AreEqual((byte)0,(await Repository.GetApplicationAsync(application.Id,CancellationToken.None)).Status);
        var existingOwner=await OwnerAsync();
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='ShopAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@existingOwner",new{existingOwner});
        var existingRequest=Shop(existingOwner) with{Url=$"shop-{application.Id:N}"};
        await Repository.RegisterShopAsync(existingRequest,CancellationToken.None);
        var person=Guid.NewGuid();
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(person) with{Url=existingRequest.Url},"通过"),true,CancellationToken.None,new(person,"new-owner")));
        Assert.AreEqual(0,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Person WHERE PersonGuid=@person;",new{person}));
    }
}
