using Dapper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task CustomerDirectoryDeletionPreservesOwnersWithShopApplications()
    {
        var owner=await OwnerAsync();
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),CancellationToken.None);
        await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("UPDATE dbo.ShopApplication SET OwnerGlobalPersonId=@owner WHERE Id=@Id",new{owner,application.Id});
        var result=await Repository.DeleteCustomerAsync(owner,Guid.NewGuid(),CancellationToken.None);
        Assert.IsFalse(result.Deleted);Assert.IsTrue(result.HasEntities);
    }
}
