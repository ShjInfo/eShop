using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task LocationChangePersistsAuditAndCollectsIssuesWithoutSeparatePrivateNotice()
    {
        var subject="map-owner-"+Guid.NewGuid();
        var application=await Repository.SubmitApplicationAsync(subject,Submit() with{Location="原地址",Latitude=31.2,Longitude=121.4},CancellationToken.None);
        var request=new ChangeApplicationLocation(Guid.NewGuid(),"新地址",31.25,121.45,"核对门面入口后修正",application.Location,application.Latitude,application.Longitude);
        var actor=Guid.NewGuid();
        var sender="platform-sender-"+Guid.NewGuid();
        var updated=await Repository.ChangeApplicationLocationAsync(application.Id,request,sender,actor,CancellationToken.None);
        Assert.AreEqual(31.25,updated.Latitude);Assert.AreEqual("新地址",updated.Location);Assert.AreEqual((byte)0,updated.Status);
        await Repository.ChangeApplicationLocationAsync(application.Id,request,sender,actor,CancellationToken.None);
        Assert.AreEqual(0,(await Repository.GetUnreadMessagesAsync(subject,null,CancellationToken.None)).Count);
        var collected=await Repository.GetApplicationReviewIssuesAsync(application.Id,CancellationToken.None);Assert.HasCount(1,collected.LocationIssues);
        Assert.Contains("原地址",collected.LocationIssues[0]);Assert.Contains("新地址",collected.LocationIssues[0]);Assert.Contains("核对门面入口后修正",collected.LocationIssues[0]);
        Assert.Contains("31.250000",collected.LocationIssues[0]);Assert.IsNull(collected.SentMessageId);
        await using var connection=new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(1,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ShopApplicationLocationChange WHERE ApplicationId=@id AND ReviewerSubject=@sender AND OldLatitude=31.2 AND NewLatitude=31.25;",new{id=application.Id,sender}));
        var conflict=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ChangeApplicationLocationAsync(application.Id,request with{Reason="不同说明"},sender,actor,CancellationToken.None));Assert.AreEqual(409,conflict.StatusCode);
        var stale=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ChangeApplicationLocationAsync(application.Id,request with{Id=Guid.NewGuid()},sender,actor,CancellationToken.None));Assert.AreEqual(409,stale.StatusCode);
    }
    [TestMethod]
    public async Task LocationChangesRequireExplanationPendingStatusAndPlatformPermission()
    {
        var application=await Repository.SubmitApplicationAsync("map-validation-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        var request=new ChangeApplicationLocation(Guid.NewGuid(),"位置",31.2,121.4,"位置核对",application.Location,application.Latitude,application.Longitude);
        var missing=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ChangeApplicationLocationAsync(application.Id,request with{Reason=""},"actor",Guid.NewGuid(),CancellationToken.None));Assert.AreEqual(400,missing.StatusCode);
        var range=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ChangeApplicationLocationAsync(application.Id,request with{Latitude=91},"actor",Guid.NewGuid(),CancellationToken.None));Assert.AreEqual(400,range.StatusCode);
        await using var app=await TestAppAsync();using var client=app.GetTestClient();client.DefaultRequestHeaders.Add("X-Test-User","customer");
        using var denied=await client.PutAsJsonAsync($"/api/platform/shop-applications/{application.Id}/location",request);Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(null,"已拒绝"),false,CancellationToken.None);
        var reviewed=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.ChangeApplicationLocationAsync(application.Id,request,"actor",Guid.NewGuid(),CancellationToken.None));Assert.AreEqual(409,reviewed.StatusCode);
    }
    [TestMethod]
    public async Task AuthorizedPlatformEndpointReturnsUpdatedApplicationAndCollectsLocationIssue()
    {
        var subject="location-api-owner-"+Guid.NewGuid();
        var application=await Repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None);
        var actor=await OwnerAsync();await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;",new{actor});
        await using var app=await TestAppAsync();using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","admin");client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());client.DefaultRequestHeaders.Add("X-Test-Subject","location-api-actor-"+Guid.NewGuid());
        using var response=await client.PutAsJsonAsync($"/api/platform/shop-applications/{application.Id}/location",new ChangeApplicationLocation(Guid.NewGuid(),"现场入口",30,120,"现场核对",application.Location,application.Latitude,application.Longitude));
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var updated=await response.Content.ReadFromJsonAsync<ShopApplicationSummary>();Assert.IsNotNull(updated);Assert.AreEqual(30,updated.Latitude);
        Assert.AreEqual(0,(await Repository.GetUnreadMessagesAsync(subject,null,CancellationToken.None)).Count);
        var issues=await client.GetFromJsonAsync<ApplicationReviewIssues>($"/api/platform/shop-applications/{application.Id}/review-issues");Assert.IsNotNull(issues);Assert.HasCount(1,issues.LocationIssues);
    }
    [TestMethod]
    public async Task AuditFailureRollsBackCoordinatesAndCollectedIssue()
    {
        var application=await Repository.SubmitApplicationAsync("map-rollback-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("CREATE FUNCTION dbo.test_audit_failure() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'simulated audit failure'; END $$; CREATE TRIGGER TestLocationAuditFailure BEFORE INSERT ON dbo.ShopApplicationLocationChange FOR EACH ROW EXECUTE FUNCTION dbo.test_audit_failure();");
        try
        {
            await Assert.ThrowsExactlyAsync<PostgresException>(()=>Repository.ChangeApplicationLocationAsync(application.Id,new(Guid.NewGuid(),"位置",31,121,"核对说明",application.Location,application.Latitude,application.Longitude),"actor",Guid.NewGuid(),CancellationToken.None));
            var unchanged = await Repository.GetApplicationAsync(application.Id, CancellationToken.None);
            Assert.AreEqual(application.Location, unchanged.Location);
            Assert.AreEqual(application.Latitude, unchanged.Latitude);
            Assert.AreEqual(application.Longitude, unchanged.Longitude);
            var issues = await Repository.GetApplicationReviewIssuesAsync(application.Id, CancellationToken.None);
            Assert.IsEmpty(issues.LocationIssues);
            Assert.AreEqual(0,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ShopApplicationLocationChange WHERE ApplicationId=@id;",new{id=application.Id}));
        }
        finally{await connection.ExecuteAsync("DROP TRIGGER TestLocationAuditFailure ON dbo.ShopApplicationLocationChange; DROP FUNCTION dbo.test_audit_failure();");}
    }
}
