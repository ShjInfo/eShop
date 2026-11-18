using Dapper;
using Npgsql;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task SystemAdministratorIsCreatedOnceAndDoesNotReuseShopOwnerIdentity()
    {
        await using var db = new NpgsqlConnection(ConnectionString);
        
        var person = Guid.NewGuid();
        var owner = await OwnerAsync();
        try
        {
            await Task.WhenAll(Repository.EnsureSystemAdministratorAsync(person, CancellationToken.None), Repository.EnsureSystemAdministratorAsync(person, CancellationToken.None));
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Person WHERE PersonGuid=@person AND Username='admin' AND IsSystemAccount=true;", new { person }));
            Assert.IsTrue(await Repository.IsPlatformAdminAsync(person, CancellationToken.None));
            Assert.IsFalse(await Repository.IsPlatformAdminAsync(owner, CancellationToken.None));
            await db.ExecuteAsync("UPDATE dbo.Person SET Active=false,Deleted=true WHERE PersonGuid=@person;", new { person });
            await Repository.EnsureSystemAdministratorAsync(person, CancellationToken.None);
            Assert.IsTrue(await Repository.IsPlatformAdminAsync(person, CancellationToken.None));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Repository.EnsureSystemAdministratorAsync(owner, CancellationToken.None));
            Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Person WHERE PersonGuid=@owner AND Username<>'admin' AND Active=true AND Deleted=false;", new { owner }));
        }
        finally
        {
            await db.ExecuteAsync("DELETE FROM dbo.PersonRoles pr USING dbo.Person p WHERE p.Id=pr.Person_Id AND p.PersonGuid=@person; DELETE FROM dbo.Person WHERE PersonGuid=@person;", new { person });
        }
    }
}
