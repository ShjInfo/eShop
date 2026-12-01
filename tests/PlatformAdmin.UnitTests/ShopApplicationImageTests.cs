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
    private static ShopApplicationImage TestPng(string name = "image.png") => new(name,Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aY1sAAAAASUVORK5CYII="));

    [TestMethod]
    public async Task ThreeImagesPersistAndSubmissionRetryDoesNotDuplicateThem()
    {
        var repository = Repository;
        var subject = Guid.NewGuid().ToString();
        var request = Submit() with { Logo=TestPng("logo.png"),BusinessLicense=TestPng("license.png"),Storefront=TestPng("front.png") };
        var result = await repository.SubmitApplicationAsync(subject,request,CancellationToken.None);
        Assert.IsTrue(result.HasLogo); Assert.IsTrue(result.HasBusinessLicense); Assert.IsTrue(result.HasStorefront);
        await repository.SubmitApplicationAsync(subject,request,CancellationToken.None);
        var image = await repository.GetApplicationImageAsync(result.Id,"license",subject,false,CancellationToken.None);
        CollectionAssert.AreEqual(request.BusinessLicense!.Content,image!.Content);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync(subject,request with { Logo=TestPng("changed.png") },CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync(subject,request with { Storefront=null },CancellationToken.None));
        var changed = request.Logo!.Content.ToArray(); changed[44] ^= 1;
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync(subject,request with { Logo=new("logo.png",changed) },CancellationToken.None));
        await using var connection = new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(3,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ShopApplicationImage WHERE ApplicationId=@Id",new {result.Id}));
    }

    [TestMethod]
    public async Task InvalidImageDoesNotSaveApplicationOrEarlierImages()
    {
        var repository = Repository;
        var subject = Guid.NewGuid().ToString();
        foreach (var image in new[] { new ShopApplicationImage("license.svg","<svg/>"u8.ToArray()),
            new ShopApplicationImage("fake.jpg",TestPng().Content),new ShopApplicationImage("empty.png",[]),
            new ShopApplicationImage("large.png",new byte[ShopApplicationImageValidation.MaxBytes+1]),TestPng("../path.png") })
        {
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync(subject,Submit() with { Logo=TestPng(),BusinessLicense=image },CancellationToken.None));
        }
        Assert.IsEmpty(await repository.GetApplicationsAsync(subject,CancellationToken.None));
    }

    [TestMethod]
    public async Task ImagesRequireOwnerOrLivePlatformAdministrator()
    {
        var subject = Guid.NewGuid().ToString();
        var application = await Repository.SubmitApplicationAsync(subject,Submit() with { BusinessLicense=TestPng() },CancellationToken.None);
        await using var app = await TestAppAsync();
        using var client = app.GetTestClient();
        var path = $"/api/shop-applications/{application.Id}/images/license";
        using var anonymous = await client.GetAsync(path,CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User","registered");
        using var other = await client.GetAsync(path,CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.NotFound,other.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Subject",subject);
        using var own = await client.GetAsync(path,CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK,own.StatusCode);
        Assert.IsTrue(own.Headers.CacheControl?.NoStore == true);
        var image = await own.Content.ReadFromJsonAsync<ShopApplicationImage>(CancellationToken.None);
        CollectionAssert.AreEqual(TestPng().Content,image!.Content);
        client.DefaultRequestHeaders.Remove("X-Test-Subject");
        var actor = await OwnerAsync();
        client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());
        using var staleRole = await client.GetAsync(path,CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.NotFound,staleRole.StatusCode);
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;",new {actor});
        using var administrator = await client.GetAsync(path,CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK,administrator.StatusCode);
    }
}
