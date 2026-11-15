using System.Net;
using System.Net.Http.Json;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task IncompleteDraftPreservesWhitespaceImagesAndUnfinishedSigning()
    {
        var subject=Guid.NewGuid().ToString(); var repository=Repository;
        var data=new ShopApplicationDraftData(Guid.NewGuid(),Name:"  未完成店铺  ",Latitude:36.8,Longitude:121.7,Logo:TestPng(),
            AgreementSigning:new("签署人",true),AgreementVersion:"template-v1");
        var request=new SaveShopApplicationDraftRequest(Guid.NewGuid(),0,data);
        var first=await repository.SaveApplicationDraftAsync(subject,request,CancellationToken.None);
        Assert.AreEqual(1L,first.Revision);
        var restored=await repository.GetApplicationDraftAsync(subject,CancellationToken.None);
        Assert.AreEqual(data.Name,restored.Data!.Name); Assert.AreEqual("",restored.Data.ContactName); Assert.AreEqual(-1,restored.Data.HostingIndex);
        Assert.IsTrue(restored.Data.AgreementSigning!.Confirmed); Assert.IsNull(restored.Data.AgreementSigning.SignaturePng);
        CollectionAssert.AreEqual(data.Logo!.Content,restored.Data.Logo!.Content);
        Assert.IsEmpty(await repository.GetApplicationsAsync(subject,CancellationToken.None));
        Assert.IsNull((await repository.GetApplicationDraftAsync("another-user",CancellationToken.None)).Data);
        var retry=await repository.SaveApplicationDraftAsync(subject,request,CancellationToken.None);
        Assert.AreEqual(first.UpdatedOnUtc,retry.UpdatedOnUtc); Assert.AreEqual(1L,retry.Revision);
    }

    [TestMethod]
    public async Task DraftRejectsStaleSaveAndStaleSubmissionWithoutOverwriting()
    {
        var subject=Guid.NewGuid().ToString(); var repository=Repository; var id=Guid.NewGuid();
        var data=new ShopApplicationDraftData(id,Name:"first");
        var first=new SaveShopApplicationDraftRequest(Guid.NewGuid(),0,data);
        await repository.SaveApplicationDraftAsync(subject,first,CancellationToken.None);
        await repository.SaveApplicationDraftAsync(subject,new(Guid.NewGuid(),1,data with {Name="second"}),CancellationToken.None);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SaveApplicationDraftAsync(subject,new(Guid.NewGuid(),1,data),CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SubmitApplicationAsync(subject,Submit() with {Id=id,DraftRevision=1},CancellationToken.None));
        var latest=await repository.GetApplicationDraftAsync(subject,CancellationToken.None);
        Assert.AreEqual(2L,latest.Revision); Assert.AreEqual("second",latest.Data!.Name);
    }

    [TestMethod]
    public async Task FormalSubmissionValidatesThenRemovesDraftAtomically()
    {
        var subject=Guid.NewGuid().ToString(); var repository=Repository; var id=Guid.NewGuid();
        await repository.SaveApplicationDraftAsync(subject,new(Guid.NewGuid(),0,new(id)),CancellationToken.None);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SubmitApplicationAsync(subject,new(id,"","","","",DraftRevision:1),CancellationToken.None));
        Assert.IsNotNull((await repository.GetApplicationDraftAsync(subject,CancellationToken.None)).Data);
        await repository.SubmitApplicationAsync(subject,Submit() with {Id=id,DraftRevision=1},CancellationToken.None);
        Assert.IsNull((await repository.GetApplicationDraftAsync(subject,CancellationToken.None)).Data);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>repository.SaveApplicationDraftAsync(subject,new(Guid.NewGuid(),0,new(id)),CancellationToken.None));
    }

    [TestMethod]
    public async Task DraftEndpointsRequireRegisteredOwnerAndDoNotCache()
    {
        var subject=Guid.NewGuid().ToString(); await using var app=await TestAppAsync(); using var client=app.GetTestClient();
        using var anonymous=await client.GetAsync("/api/shop-applications/draft",CancellationToken.None); Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User","guest");
        using var guest=await client.GetAsync("/api/shop-applications/draft",CancellationToken.None); Assert.AreEqual(HttpStatusCode.Forbidden,guest.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","registered");client.DefaultRequestHeaders.Add("X-Test-Subject",subject);
        using var saved=await client.PutAsJsonAsync("/api/shop-applications/draft",new SaveShopApplicationDraftRequest(Guid.NewGuid(),0,new(Guid.NewGuid(),Name:"private draft")),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode); Assert.IsTrue(saved.Headers.CacheControl?.NoStore==true);
        client.DefaultRequestHeaders.Remove("X-Test-Subject");
        var other=await client.GetFromJsonAsync<ShopApplicationDraft>("/api/shop-applications/draft",CancellationToken.None); Assert.IsNull(other!.Data);
    }
}
