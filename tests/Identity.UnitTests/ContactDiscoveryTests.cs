using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.Chat;
using eShop.Identity.API.Data;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;
public sealed partial class UnifiedAuthenticationTests
{
    private static async Task<JsonDocument> PsiClient(object data)
    {
        var start=new ProcessStartInfo("node"){RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src/ContactDiscovery.Runtime/test-client.cjs")))root=root.Parent;
        Assert.IsNotNull(root,"Run the integration tests from a repository checkout with the PSI test SDK installed.");
        start.ArgumentList.Add(Path.Combine(root.FullName,"src/ContactDiscovery.Runtime/test-client.cjs"));
        using var process=Process.Start(start)!;var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(data));process.StandardInput.Close();await process.WaitForExitAsync();
        Assert.AreEqual(0,process.ExitCode,await error);return JsonDocument.Parse(await output);
    }
    [TestMethod]
    public async Task PhoneDiscoveryRequiresBothConsentsVerifiedPhoneAndRechecksCandidateBeforeRequest()
    {
        var(aId,aName,_,_)=await CreateUser();var(bId,bName,_,_)=await CreateUser();var(cId,_,_,_)=await CreateUser();
        var at=await Login(aName);var bt=await Login(bName);using var a=_app.GetTestClient();using var b=_app.GetTestClient();
        a.DefaultRequestHeaders.Authorization=new("Bearer",at.AccessToken);b.DefaultRequestHeaders.Authorization=new("Bearer",bt.AccessToken);
        const string root="/api/identity/contact-discovery/";
        using(var guest=_app.GetTestClient()){using var denied=await guest.GetAsync(root+"settings");Assert.AreEqual(HttpStatusCode.Unauthorized,denied.StatusCode);}
        var initial=await a.GetFromJsonAsync<ContactDiscoverySettings>(root+"settings");Assert.IsFalse(initial!.DiscoverContacts);Assert.IsFalse(initial.AllowPhoneDiscovery);
        using(var off=await a.PostAsJsonAsync(root+"start",new ContactDiscoveryStartInput(1)))Assert.AreEqual(HttpStatusCode.Conflict,off.StatusCode);
        using(var unverified=await b.PostAsJsonAsync(root+"settings",new ContactDiscoverySettingsInput(false,true)))Assert.AreEqual(HttpStatusCode.Conflict,unverified.StatusCode);
        await using(var scope=_app.Services.CreateAsyncScope()){
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var target=await db.Users.SingleAsync(u=>u.Id==bId);target.PhoneNumber="+12025550101";target.PhoneNumberConfirmed=true;
            var excluded=await db.Users.SingleAsync(u=>u.Id==cId);excluded.PhoneNumber="+12025550102";excluded.PhoneNumberConfirmed=true;await db.SaveChangesAsync();
        }
        using(var on=await a.PostAsJsonAsync(root+"settings",new ContactDiscoverySettingsInput(true,false)))on.EnsureSuccessStatusCode();
        using(var on=await b.PostAsJsonAsync(root+"settings",new ContactDiscoverySettingsInput(true,true)))on.EnsureSuccessStatusCode();
        using var startReply=await a.PostAsJsonAsync(root+"start",new ContactDiscoveryStartInput(3));startReply.EnsureSuccessStatusCode();
        var batch=(await startReply.Content.ReadFromJsonAsync<ContactDiscoveryStart>())!;
        using(var wrongOwner=await b.PostAsJsonAsync(root+"evaluate",new ContactDiscoveryEvaluate(batch.Session,"AA==")))Assert.AreEqual(HttpStatusCode.Conflict,wrongOwner.StatusCode);
        using var client=await PsiClient(new{action="request",phones=new[]{"+12025550101","+12025550102","+12025550199"}});
        using var evalReply=await a.PostAsJsonAsync(root+"evaluate",new ContactDiscoveryEvaluate(batch.Session,client.RootElement.GetProperty("request").GetString()!));evalReply.EnsureSuccessStatusCode();
        var evaluated=(await evalReply.Content.ReadFromJsonAsync<ContactDiscoveryEvaluation>())!;
        using var final=await PsiClient(new{action="finish",key=client.RootElement.GetProperty("key").GetString(),setup=batch.Setup,response=evaluated.Response});
        CollectionAssert.AreEqual(new[]{0},final.RootElement.GetProperty("indices").EnumerateArray().Select(x=>x.GetInt32()).ToArray());
        var lookup=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("jsh-contact-discovery-v1:+12025550101"))).ToLowerInvariant();
        using var result=await a.PostAsJsonAsync(root+"candidates",new ContactDiscoveryResolve(batch.Session,[lookup]));result.EnsureSuccessStatusCode();
        var candidate=(await result.Content.ReadFromJsonAsync<ContactDiscoveryCandidate[]>())!.Single();Assert.AreEqual(bName,candidate.Name);
        using(var wrongActor=await b.PostAsJsonAsync(root+"validate",new ContactDiscoveryTicket(candidate.Ticket)))Assert.AreEqual(HttpStatusCode.Conflict,wrongActor.StatusCode);
        using(var valid=await a.PostAsJsonAsync(root+"validate",new ContactDiscoveryTicket(candidate.Ticket)))valid.EnsureSuccessStatusCode();
        using(var off=await b.PostAsJsonAsync(root+"settings",new ContactDiscoverySettingsInput(false,false)))off.EnsureSuccessStatusCode();
        using(var revoked=await a.PostAsJsonAsync(root+"validate",new ContactDiscoveryTicket(candidate.Ticket)))Assert.AreEqual(HttpStatusCode.Conflict,revoked.StatusCode);
        using(var fast=await a.PostAsJsonAsync(root+"start",new ContactDiscoveryStartInput(1)))Assert.AreEqual(HttpStatusCode.TooManyRequests,fast.StatusCode);
        using(var off=await a.PostAsJsonAsync(root+"settings",new ContactDiscoverySettingsInput(false,false)))off.EnsureSuccessStatusCode();
        await using var audit=_app.Services.CreateAsyncScope();var persisted=await audit.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.SingleAsync(u=>u.Id==aId);
        Assert.IsFalse(persisted.DiscoverContacts);Assert.AreEqual(3,persisted.ContactDiscoveryBudgetCount);
        var events=await audit.ServiceProvider.GetRequiredService<ApplicationDbContext>().AccountSecurityEvents.Where(e=>e.UserId==aId&&e.Kind=="contact_discovery_consent_changed").ToArrayAsync();
        Assert.IsTrue(events.Length>=2);Assert.IsFalse(events.Any(e=>e.Details.Contains("+1202555")));
    }
}
