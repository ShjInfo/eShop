using System.Net;
using System.Net.Http.Json;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task AutomaticCheckCollectsFieldErrorsWithoutSavingOrReviewing()
    {
        var subject=Guid.NewGuid().ToString(); var repository=Repository;
        var data=new ShopApplicationDraftData(Guid.NewGuid(),Phone:"letters",CategoryId:999,Latitude:91,Longitude:120,AgreementVersion:"missing",
            AgreementSigning:new("",true));
        var result=await repository.CheckApplicationAsync(subject,new(data),CancellationToken.None);
        foreach(var field in new[]{"Name","ContactName","Phone","CategoryId","HostingIndex","Location","AgreementVersion","AgreementSignerName","AgreementFiles"})
            Assert.IsTrue(result.Issues.Any(x=>x.Field==field&&x.Severity=="error"),field);
        Assert.IsNull((await repository.GetApplicationDraftAsync(subject,CancellationToken.None)).Data);
        Assert.IsEmpty(await repository.GetApplicationsAsync(subject,CancellationToken.None));
    }
    [TestMethod]
    public async Task CheckAllowsOptionalMaterialAndInternationalPhoneButDetectsBadFiles()
    {
        var data=new ShopApplicationDraftData(Guid.NewGuid(),"店铺","联系人","+86 (010) 1234-5678",Latitude:31.2,Longitude:121.4,HostingIndex:0);
        var valid=await Repository.CheckApplicationAsync(Guid.NewGuid().ToString(),new(data),CancellationToken.None);
        Assert.IsFalse(valid.Issues.Any(x=>x.Severity=="error"));
        var bad=await Repository.CheckApplicationAsync(Guid.NewGuid().ToString(),new(data with {Logo=new("bad.png","not an image"u8.ToArray())},CheckFiles:true),CancellationToken.None);
        Assert.IsTrue(bad.Issues.Any(x=>x.Field=="Logo"));
    }
    [TestMethod]
    public async Task ValidateEndpointRejectsGuestsAndSubmitReturnsStructuredFields()
    {
        await using var app=await TestAppAsync();using var client=app.GetTestClient();
        var data=new ShopApplicationDraftData(Guid.NewGuid());
        using var anonymous=await client.PostAsJsonAsync("/api/shop-applications/validate",new ShopApplicationCheckRequest(data),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User","guest");
        using var guest=await client.PostAsJsonAsync("/api/shop-applications/validate",new ShopApplicationCheckRequest(data),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.Forbidden,guest.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","registered");
        using var check=await client.PostAsJsonAsync("/api/shop-applications/validate",new ShopApplicationCheckRequest(data),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.OK,check.StatusCode);Assert.IsTrue(check.Headers.CacheControl?.NoStore==true);
        using var submitted=await client.PostAsJsonAsync("/api/shop-applications",new SubmitShopApplicationRequest(data.RequestId,"","","letters",""),CancellationToken.None);
        Assert.AreEqual(HttpStatusCode.BadRequest,submitted.StatusCode);
        using var problem=System.Text.Json.JsonDocument.Parse(await submitted.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.IsTrue(problem.RootElement.GetProperty("errors").TryGetProperty("Name",out _));
        Assert.IsTrue(problem.RootElement.GetProperty("errors").TryGetProperty("Phone",out _));
        Assert.IsTrue(problem.RootElement.GetProperty("issues").GetArrayLength()>1);
    }
    [TestMethod]
    public async Task SubmissionResponseRetryStillWorksAfterDraftWasRemoved()
    {
        var subject=Guid.NewGuid().ToString();var id=Guid.NewGuid();var repository=Repository;
        await repository.SaveApplicationDraftAsync(subject,new(Guid.NewGuid(),0,new(id)),CancellationToken.None);
        var request=Submit() with {Id=id,DraftRevision=1};
        await repository.SubmitApplicationAsync(subject,request,CancellationToken.None);
        var result=await repository.CheckApplicationAsync(subject,PlatformAdminRepository.CheckRequest(request),CancellationToken.None);
        Assert.IsFalse(result.Issues.Any(x=>x.Code=="draft.conflict"));
    }
}
