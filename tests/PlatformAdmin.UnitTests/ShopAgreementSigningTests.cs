using System.Net;
using System.Net.Http.Json;
using System.Text;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task SigningArchivesIdentityTimeFilesAndOriginalVersion()
    {
        var repository = Repository;
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7\nOriginal agreement test fixture");
        var version = await repository.UploadAgreementAsync(new("terms.pdf",pdf),CancellationToken.None);
        var subject = Guid.NewGuid().ToString();
        var request = Submit() with { AgreementVersion=version,AgreementSigning=new("签署人",true,TestPng().Content,new("signed.pdf",pdf,"application/pdf")) };
        var before = DateTime.UtcNow.AddSeconds(-1);
        var application = await repository.SubmitApplicationAsync(subject,request,CancellationToken.None);
        Assert.IsTrue(application.HasAgreementSigning); Assert.IsTrue(application.HasAgreementSignature); Assert.IsTrue(application.HasSignedAgreementFile);
        Assert.AreEqual("签署人",application.AgreementSignerName);
        Assert.IsTrue(application.AgreementSignedOnUtc >= before && application.AgreementSignedOnUtc <= DateTime.UtcNow.AddSeconds(1));
        await repository.UploadAgreementAsync(new("new-version.pdf",Encoding.ASCII.GetBytes("%PDF-1.7\nNew version")),CancellationToken.None);
        var source = await repository.GetAgreementArchiveAsync(application.Id,"source",subject,false,CancellationToken.None);
        CollectionAssert.AreEqual(pdf,source!.Content);
        CollectionAssert.AreEqual(TestPng().Content,(await repository.GetAgreementArchiveAsync(application.Id,"signature",subject,false,CancellationToken.None))!.Content);
        var retry = await repository.SubmitApplicationAsync(subject,request,CancellationToken.None);
        Assert.AreEqual(application.AgreementSignedOnUtc,retry.AgreementSignedOnUtc);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SubmitApplicationAsync(subject,request with { AgreementSigning=request.AgreementSigning with { SignerName="更换签署人" } },CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SubmitApplicationAsync(subject,request with { AgreementSigning=null },CancellationToken.None));
    }

    [TestMethod]
    public async Task SignedFileAloneAndTemplateSnapshotAreSupported()
    {
        var repository = Repository;
        var subject = Guid.NewGuid().ToString();
        var application = await repository.SubmitApplicationAsync(subject,Submit() with { AgreementVersion="template-v1",AgreementSigning=new("测试人",true,null,new("signed.png",TestPng().Content,"image/png")) },CancellationToken.None);
        Assert.IsFalse(application.HasAgreementSignature); Assert.IsTrue(application.HasSignedAgreementFile);
        var source = await repository.GetAgreementArchiveAsync(application.Id,"source",subject,false,CancellationToken.None);
        StringAssert.Contains(Encoding.UTF8.GetString(source!.Content),"待正式发布");
        Assert.IsNull(await repository.GetAgreementArchiveAsync(application.Id,"signature",subject,false,CancellationToken.None));
    }

    [TestMethod]
    public async Task SigningRequiresNameConsentVersionAndValidFiles()
    {
        var repository = Repository;
        var subject = Guid.NewGuid().ToString();
        var valid = new ShopAgreementSigning("签署人",true,TestPng().Content);
        foreach (var invalid in new[] { valid with { Confirmed=false }, valid with { SignerName="" },valid with { SignaturePng=null },
            valid with { SignaturePng=new byte[524289] },valid with { SignedFile=new("fake.pdf","not pdf"u8.ToArray(),"application/pdf") },
            valid with { SignedFile=new("large.pdf",new byte[5242881],"application/pdf") } })
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SubmitApplicationAsync(subject,Submit() with { AgreementVersion="template-v1",AgreementSigning=invalid },CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SubmitApplicationAsync(subject,Submit() with { AgreementSigning=valid },CancellationToken.None));
        Assert.IsEmpty(await repository.GetApplicationsAsync(subject,CancellationToken.None));
    }

    [TestMethod]
    public async Task SigningArchiveRejectsAnonymousOtherApplicantsAndGuests()
    {
        var subject = Guid.NewGuid().ToString();
        var application = await Repository.SubmitApplicationAsync(subject,Submit() with { AgreementVersion="template-v1",AgreementSigning=new("测试人",true,TestPng().Content) },CancellationToken.None);
        await using var app = await TestAppAsync(); using var client = app.GetTestClient();
        var path = $"/api/shop-applications/{application.Id}/agreement-archive/source";
        using var anonymous = await client.GetAsync(path,CancellationToken.None); Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User","registered");
        using var other = await client.GetAsync(path,CancellationToken.None); Assert.AreEqual(HttpStatusCode.NotFound,other.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Subject",subject);
        using var own = await client.GetAsync(path,CancellationToken.None); Assert.AreEqual(HttpStatusCode.OK,own.StatusCode); Assert.IsTrue(own.Headers.CacheControl?.NoStore == true);
        client.DefaultRequestHeaders.Remove("X-Test-User"); client.DefaultRequestHeaders.Add("X-Test-User","guest");
        using var guest = await client.GetAsync(path,CancellationToken.None); Assert.AreEqual(HttpStatusCode.Forbidden,guest.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User"); client.DefaultRequestHeaders.Add("X-Test-User","registered");
        client.DefaultRequestHeaders.Remove("X-Test-Subject");
        var actor = await OwnerAsync(); client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());
        using var staleRole = await client.GetAsync(path,CancellationToken.None); Assert.AreEqual(HttpStatusCode.NotFound,staleRole.StatusCode);
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;",new {actor});
        using var administrator = await client.GetAsync(path,CancellationToken.None); Assert.AreEqual(HttpStatusCode.OK,administrator.StatusCode);
        Assert.AreEqual(subject,await connection.ExecuteScalarAsync<string>("SELECT SignerSubject FROM dbo.ShopApplicationAgreementSigning WHERE ApplicationId=@Id",new {application.Id}));
    }
}
