using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Data;
using eShop.ServiceDefaults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

public sealed partial class UnifiedAuthenticationTests
{
    [TestMethod]
    public async Task CommunityCaptainCandidateResolvesExistingAccountOnlyForAdministrator()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (_,name,person,_)=await CreateUser();var member=await Login(name);
        async Task<HttpResponseMessage> Resolve(string username,string token)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,"/api/identity/admin/community-captains/resolve") {Content=JsonContent.Create(new CommunityCaptainCandidateRequest(username))};
            request.Headers.Authorization=new("Bearer",token);return await _client.SendAsync(request);
        }
        using(var denied=await Resolve(name,member.AccessToken))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var found=await Resolve(name.ToUpperInvariant(),admin.AccessToken))
        {Assert.AreEqual(HttpStatusCode.OK,found.StatusCode);using var json=await System.Text.Json.JsonDocument.ParseAsync(await found.Content.ReadAsStreamAsync());Assert.AreEqual(person,json.RootElement.GetProperty("id").GetGuid());}
        using(var no=await Resolve("missing-"+Guid.NewGuid().ToString("N"),admin.AccessToken))Assert.AreEqual(HttpStatusCode.BadRequest,no.StatusCode);
        using(var no=await Resolve(adminName,admin.AccessToken))Assert.AreEqual(HttpStatusCode.BadRequest,no.StatusCode);
    }
    [TestMethod]
    public async Task CommunityAccountExecutionRequiresSignedDecisionAndRevokesSessionsIdempotently()
    {
        var previous=_app.Configuration["CommunityCaptains:ExecutionKey"];
        _app.Configuration["CommunityCaptains:ExecutionKey"]=new string('c',64);
        try
        {
            var (actorId,_,actor,_)=await CreateUser();
            var (targetId,targetName,target,_)=await CreateUser();var login=await Login(targetName);
            var ticket=new CommunityAccountExecution(actor,target,false,"团长会议协商并备案的封号决定",Guid.NewGuid(),DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds());
            async Task<HttpResponseMessage> Send(CommunityAccountExecution input,string? signature)
            {
                using var request=new HttpRequestMessage(HttpMethod.Put,"/api/identity/internal/community-account-execution") {Content=JsonContent.Create(input)};
                if(signature is not null)request.Headers.Add("X-Community-Execution",signature);
                return await _client.SendAsync(request);
            }
            using(var unsigned=await Send(ticket,null))Assert.AreEqual(HttpStatusCode.Unauthorized,unsigned.StatusCode);
            var signature=ticket.Sign(_app.Configuration)!;
            using(var altered=await Send(ticket with {Active=true},signature))Assert.AreEqual(HttpStatusCode.Unauthorized,altered.StatusCode);
            using(var result=await Send(ticket,signature))Assert.AreEqual(HttpStatusCode.OK,result.StatusCode,await result.Content.ReadAsStringAsync());
            using(var duplicate=await Send(ticket,signature))Assert.AreEqual(HttpStatusCode.OK,duplicate.StatusCode);
            using(var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context"))
            {
                request.Headers.Authorization=new("Bearer",login.AccessToken);
                using var revoked=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.Unauthorized,revoked.StatusCode);
            }
            await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var logs=await db.ActivityLogs.AsNoTracking().Where(x=>x.OperationId==ticket.DecisionId).ToArrayAsync();
            Assert.HasCount(1,logs);Assert.AreEqual(actorId,logs[0].PersonId);Assert.AreEqual(targetId,logs[0].UserId);
            Assert.IsTrue(await db.AccountSessions.Where(x=>x.UserId==targetId).AllAsync(x=>x.RevokedOnUtc.HasValue));
            var enable=ticket with {Active=true,DecisionId=Guid.NewGuid(),Reason="重新协商后解封"};
            using(var result=await Send(enable,enable.Sign(_app.Configuration)))
            {Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);Assert.IsTrue((await result.Content.ReadFromJsonAsync<AccountStatusResult>())!.Active);}
        }
        finally{_app.Configuration["CommunityCaptains:ExecutionKey"]=previous;}
    }
}
