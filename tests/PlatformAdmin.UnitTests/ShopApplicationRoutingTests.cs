using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ApprovalAssignsStableInternalRouteWithoutReviewInput()
    {
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),CancellationToken.None);
        var owner=await OwnerAsync();
        var review=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner) with{Url="",SslEnabled=true,SecureUrl="https://tampered.example.com",Hosts="tampered"},"通过"),true,CancellationToken.None);
        await using var connection=new NpgsqlConnection(ConnectionString);
        var row=await connection.QuerySingleAsync<RouteRow>("SELECT Url,SslEnabled,SecureUrl,Hosts FROM dbo.Shop WHERE Id=@id",new{id=review.ShopId});
        Assert.AreEqual($"shop-{application.Id:N}",row.Url);Assert.IsFalse(row.SslEnabled);
        Assert.AreEqual("",row.SecureUrl);Assert.AreEqual("",row.Hosts);
        var retry=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(null,"重试"),true,CancellationToken.None);
        Assert.AreEqual(review.ShopId,retry.ShopId);
    }
    [TestMethod]
    public async Task SelfHostedExternalRouteIsArchivedButPlatformAlwaysUsesInternalRoute()
    {
        var request=Submit() with{HostingMode="self",ExternalUrl=" https://self.example.com/shop "};
        var application=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),request,CancellationToken.None);
        Assert.AreEqual("https://self.example.com/shop",application.ExternalUrl);
        var owner=await OwnerAsync();
        var review=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(owner) with{Url="https://other.example.com"},"通过"),true,CancellationToken.None);
        await using var connection=new NpgsqlConnection(ConnectionString);
        var row=await connection.QuerySingleAsync<RouteRow>("SELECT Url,SslEnabled,SecureUrl,Hosts FROM dbo.Shop WHERE Id=@id",new{id=review.ShopId});
        Assert.AreEqual($"shop-{application.Id:N}",row.Url);Assert.IsFalse(row.SslEnabled);
        Assert.AreEqual("",row.SecureUrl);Assert.AreEqual("",row.Hosts);
        var other=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit() with{HostingMode="self"},CancellationToken.None);
        var fallback=await Repository.ReviewApplicationAsync(other.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        Assert.AreEqual($"shop-{other.Id:N}",await connection.QuerySingleAsync<string>("SELECT Url FROM dbo.Shop WHERE Id=@id",new{id=fallback.ShopId}));
    }
    [TestMethod]
    public async Task ExternalRouteRejectsInvalidInputAndChecksChangedRetry()
    {
        foreach(var url in new[]{"ftp://example.com","https://user:secret@example.com","invalid","https://example.com/#part"})
        {
            var request=Submit() with{HostingMode="self",ExternalUrl=url};
            var checks=PlatformAdminRepository.CheckApplicationFields(PlatformAdminRepository.CheckRequest(request));
            Assert.IsTrue(checks.Any(x=>x.Field=="ExternalUrl"));
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),request,CancellationToken.None));
        }
        var valid=Submit() with{HostingMode="self",ExternalUrl="https://retry.example.com"};
        var subject=Guid.NewGuid().ToString();
        await Repository.SubmitApplicationAsync(subject,valid,CancellationToken.None);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.SubmitApplicationAsync(subject,valid with{ExternalUrl="https://changed.example.com"},CancellationToken.None));
    }
    private sealed class RouteRow
    {
        public string Url{get;set;}="";
        public bool SslEnabled{get;set;}
        public string? SecureUrl{get;set;}
        public string? Hosts{get;set;}
    }
}
