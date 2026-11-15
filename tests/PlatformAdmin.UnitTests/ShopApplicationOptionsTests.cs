using System.Text;
using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task SelfHostedApplicationIsIdentifiedAfterApproval()
    {
        var repository = Repository;
        var application = await repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit() with { HostingMode="self", CategoryId=1 },CancellationToken.None);
        var approved = await repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        Assert.IsTrue(await repository.IsSelfHostedApplicationAsync(approved.ShopId!.Value,CancellationToken.None));
        Assert.IsFalse(await repository.IsSelfHostedApplicationAsync(int.MaxValue,CancellationToken.None));
    }

    [TestMethod]
    public async Task OnlyLivePlatformAdministratorCanUploadAgreement()
    {
        await using var app = await TestAppAsync();
        using var client = app.GetTestClient();
        var upload = new UploadShopAgreementRequest("terms.pdf",Encoding.ASCII.GetBytes("%PDF-1.7\nTest fixture"));
        using var anonymous = await client.PostAsJsonAsync("/api/platform/shop-agreement",upload);
        Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User","registered");
        using var nonAdmin = await client.PostAsJsonAsync("/api/platform/shop-agreement",upload);
        Assert.AreEqual(HttpStatusCode.Forbidden,nonAdmin.StatusCode);
        var actor = await OwnerAsync();
        client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());
        // Scope alone is insufficient without the live database role.
        using var staleRole = await client.PostAsJsonAsync("/api/platform/shop-agreement",upload);
        Assert.AreEqual(HttpStatusCode.Forbidden,staleRole.StatusCode);
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;",new { actor });
        using var published = await client.PostAsJsonAsync("/api/platform/shop-agreement",upload);
        Assert.AreEqual(HttpStatusCode.OK,published.StatusCode);
        var version = await published.Content.ReadFromJsonAsync<string>();
        client.DefaultRequestHeaders.Clear();
        using var download = await client.GetAsync("/api/shop-agreement?version="+version+"&download=true");
        Assert.AreEqual("application/pdf",download.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("attachment",download.Content.Headers.ContentDisposition?.DispositionType);
        CollectionAssert.AreEqual(upload.Content,await download.Content.ReadAsByteArrayAsync());
    }

    [TestMethod]
    public async Task LocationHostingAndCategorySurviveSubmissionAndRetry()
    {
        var request = Submit() with { CategoryId = 1, Location = "测试位置", Latitude = 31.2, Longitude = 121.4, HostingMode = "self", AgreementVersion = "template-v1" };
        var subject = Guid.NewGuid().ToString();
        var repository = Repository;
        var result = await repository.SubmitApplicationAsync(subject,request,CancellationToken.None);
        Assert.AreEqual(request.Location,result.Location);
        Assert.AreEqual(request.Latitude,result.Latitude);
        Assert.AreEqual(request.Longitude,result.Longitude);
        Assert.AreEqual("self",result.HostingMode);
        Assert.AreEqual("测试分类",result.CategoryName);
        Assert.AreEqual("template-v1",result.AgreementVersion);
        Assert.AreEqual(result.Id,(await repository.SubmitApplicationAsync(subject,request,CancellationToken.None)).Id);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.SubmitApplicationAsync(subject,request with { HostingMode="platform" },CancellationToken.None));
    }

    [TestMethod]
    public async Task InvalidCoordinatesCategoryHostingAndAgreementAreRejected()
    {
        var invalid = new[] { Submit() with { Latitude=31,Longitude=null }, Submit() with { Latitude=91,Longitude=120 },
            Submit() with { Latitude=double.NaN,Longitude=120 }, Submit() with { HostingMode="other" },
            Submit() with { CategoryId=999 }, Submit() with { AgreementVersion="unknown" } };
        foreach (var request in invalid)
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),request,CancellationToken.None));
    }

    [TestMethod]
    public async Task AgreementUploadPreservesVersionsAndRejectsNonPdf()
    {
        var repository = Repository;
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.UploadAgreementAsync(new("wrong.pdf",Encoding.UTF8.GetBytes("<html>bad</html>")),CancellationToken.None));
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7\nTest fixture");
        var first = await repository.UploadAgreementAsync(new("first.pdf",pdf),CancellationToken.None);
        var second = await repository.UploadAgreementAsync(new("second.pdf",pdf),CancellationToken.None);
        Assert.AreNotEqual(first,second);
        Assert.AreEqual("first.pdf",(await repository.GetAgreementAsync(Guid.Parse(first),CancellationToken.None))?.FileName);
        CollectionAssert.AreEqual(pdf,(await repository.GetAgreementAsync(Guid.Parse(second),CancellationToken.None))!.Content);
    }
}
