using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ReviewOptionsRequireAdministratorAndReturnUsableNames()
    {
        var actor=await OwnerAsync();
        await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("""
            INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;
            INSERT INTO dbo.ShopCategory(Id,Name,Published,Deleted,DisplayOrder) VALUES(9101,'隐藏分类',false,false,0),(9102,'删除分类',true,true,0);
            INSERT INTO dbo.ShopStorage(Id,Name) VALUES(9101,'');
            """,new{actor});
        await using var app=await TestAppAsync();
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/api/platform/shop-applications/review-options")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User","registered");
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync("/api/platform/shop-applications/review-options")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());
        var response=await client.GetAsync("/api/platform/shop-applications/review-options");
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        Assert.IsTrue(response.Headers.CacheControl?.NoStore==true);
        var options=await response.Content.ReadFromJsonAsync<ShopReviewOptions>();
        Assert.AreEqual("测试分类",options!.Categories.Single(x=>x.Id==1).Name);
        Assert.AreEqual("默认仓储",options.Storages.Single(x=>x.Id==1).Name);
        Assert.IsFalse(options.Categories.Any(x=>x.Id is 9101 or 9102));
        Assert.IsFalse(options.Storages.Any(x=>x.Id==9101));
    }
    [TestMethod]
    public async Task ApprovalUsesReviewedLocationAndIgnoresClientAddress()
    {
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit() with{Location="审核确认的门店位置"},CancellationToken.None);
        var owner=await OwnerAsync();
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner) with{AddressId=-99},"通过"),true,CancellationToken.None);
        await using var connection=new NpgsqlConnection(ConnectionString);
        var address=await connection.QuerySingleAsync<string>("SELECT a.Address1 FROM dbo.Shop s JOIN dbo.Address a ON a.Id=s.AddressId WHERE s.Id=@id",new{id=approved.ShopId});
        Assert.AreEqual("审核确认的门店位置",address);
        var retry=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(null,"重试"),true,CancellationToken.None);
        Assert.AreEqual(approved.ShopId,retry.ShopId);
    }
    [TestMethod]
    public async Task ApprovalRejectsNoLongerSelectableReference()
    {
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),CancellationToken.None);
        var owner=await OwnerAsync();
        try
        {
            await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner) with{StorageId=9199},"通过"),true,CancellationToken.None);
            Assert.Fail("不可用的仓储应被拒绝");
        }
        catch(ShopRegistrationException ex){Assert.Contains("不可用",ex.Message);}
        Assert.AreEqual((byte)0,(await Repository.GetApplicationAsync(application.Id,CancellationToken.None)).Status);
    }
}
