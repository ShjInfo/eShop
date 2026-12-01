using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task OneCustomerCannotOwnTwoShopsEvenIfFirstIsDisabled()
    {
        var owner=await OwnerAsync();
        var firstApp=await Repository.SubmitApplicationAsync("single-owner-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        var first=await Repository.ReviewApplicationAsync(firstApp.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,CancellationToken.None);
        var secondApp=await Repository.SubmitApplicationAsync("another-applicant-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        var failure=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ReviewApplicationAsync(secondApp.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,CancellationToken.None));
        Assert.AreEqual(409,failure.StatusCode);
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=true WHERE Id=@id",new{id=first.ShopId});
        var direct=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.RegisterShopAsync(Shop(owner),CancellationToken.None));
        Assert.AreEqual(409,direct.StatusCode);
        var bypass=await Assert.ThrowsExactlyAsync<PostgresException>(()=>db.ExecuteAsync("""
            INSERT INTO dbo.Shop(ShopInstanceKey,Name,State,OwnerId,ShopCategoryId,StorageId,ShortDescription,FullDescription,Url,SslEnabled,SecureUrl,Hosts,AddressId,DatabaseProvisioningStatus)
            SELECT gen_random_uuid(),Name,State,OwnerId,ShopCategoryId,StorageId,ShortDescription,FullDescription,
                @url,SslEnabled,SecureUrl,Hosts,AddressId,0 FROM dbo.Shop WHERE Id=@id;
            """,new{id=first.ShopId,url="bypass-"+Guid.NewGuid().ToString("N")}));
        Assert.AreEqual("23505",bypass.SqlState);Assert.AreEqual("ux_shop_oneowner",bypass.ConstraintName);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId WHERE p.PersonGuid=@owner",new{owner}));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT Status::int FROM dbo.ShopApplication WHERE Id=@id",new{id=secondApp.Id}));
    }

    [TestMethod]
    public async Task ApprovedOwnerCannotSubmitAnotherApplicationButCanRetryOriginal()
    {
        var subject="single-subject-"+Guid.NewGuid();var request=Submit();
        var first=await Repository.SubmitApplicationAsync(subject,request,CancellationToken.None);
        await Repository.ReviewApplicationAsync(first.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        Assert.AreEqual(first.Id,(await Repository.SubmitApplicationAsync(subject,request,CancellationToken.None)).Id);
        var error=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None));
        Assert.AreEqual(409,error.StatusCode);
    }

    [TestMethod]
    public async Task ConcurrentApplicationsForOneOwnerCreateExactlyOneShop()
    {
        var owner=await OwnerAsync();
        var a=await Repository.SubmitApplicationAsync("owner-race-a-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        var b=await Repository.SubmitApplicationAsync("owner-race-b-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        async Task<bool> Approve(ShopApplicationSummary app)
        {
            try {await Repository.ReviewApplicationAsync(app.Id,Guid.NewGuid(),new(Shop(owner),"通过"),true,CancellationToken.None);return true;}
            catch(ShopRegistrationException error) when(error.StatusCode==409){return false;}
        }
        var results=await Task.WhenAll(Approve(a),Approve(b));
        Assert.AreEqual(1,results.Count(result=>result));
    }
}
