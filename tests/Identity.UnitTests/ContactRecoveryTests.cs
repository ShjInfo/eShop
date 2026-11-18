using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using eShop.Identity.API.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

public sealed partial class UnifiedAuthenticationTests
{
    private static readonly TestContactDelivery ContactDelivery=new();

    [TestMethod]
    public async Task ReservedContactFeatureIsClosedWhileManualResetRemainsAvailable()
    {
        var (_,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,hash)=await CreateUser();var customer=await Login(name);
        var email=NewDestination("email");await SetContact(id,"email",email,true);
        await using var closed=await CreateApp(contactRecoveryEnabled:false);using var client=closed.GetTestClient();
        client.DefaultRequestHeaders.Authorization=new("Bearer",customer.AccessToken);
        var challenge=Guid.NewGuid();
        foreach(var (path,body) in new (string,object)[]{
            ("registration/send",new ContactCodeRequest("email",email)),
            ("binding/send",new BindingCodeRequest("email")),
            ("verify",new VerifyContactCode(challenge,"12345678")),
            ("recovery/send",new ContactCodeRequest("email",email)),
            ("recovery/complete",new CompleteContactRecovery(challenge,"12345678","Changed123$","Changed123$"))})
        {
            using var response=await client.PostAsJsonAsync("/api/identity/contact/"+path,body);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable,response.StatusCode);
        }
        await using(var scope=closed.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.AreEqual(0,await db.ContactCodeChallenges.CountAsync(x=>x.Destination==email.ToUpperInvariant()));
            Assert.AreEqual(hash,(await db.Users.SingleAsync(x=>x.Id==id)).PasswordHash);
        }
        client.DefaultRequestHeaders.Authorization=new("Bearer",admin.AccessToken);
        using var manual=await client.PostAsJsonAsync($"/api/identity/admin/users/{id}/reset-password",new IssueCustomerPasswordReset(Password,"  已核实身份，手工复位  "));
        Assert.AreEqual(HttpStatusCode.OK,manual.StatusCode,await manual.Content.ReadAsStringAsync());
        await using var auditScope=closed.Services.CreateAsyncScope();
        var audit=await auditScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ActivityLogs.SingleAsync(x=>x.UserId==id);
        Assert.AreEqual("已核实身份，手工复位",audit.Reason);
    }

    [TestMethod]
    [DataRow("email")]
    [DataRow("sms")]
    public async Task VerifiedContactCanResetPasswordOnceWithoutChangingIdentity(string channel)
    {
        var (id,name,person,_)=await CreateUser();
        var destination=NewDestination(channel);
        await SetContact(id,channel,destination,true);
        var original=await Login(name);
        var challenge=await SendContact("recovery",channel,destination);
        var code=await DeliveredCode(challenge.ChallengeId);
        await using(var scope=_app.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.IsFalse((await db.Users.SingleAsync(u=>u.Id==id)).PasswordResetRequired);
            var saved=await db.ContactCodeChallenges.SingleAsync(c=>c.Id==challenge.ChallengeId);
            Assert.AreNotEqual(code,saved.CodeHash);Assert.AreNotEqual(code,challenge.Message);
        }
        Assert.AreEqual(id,(await Context(original.AccessToken)).Subject,"发送请求本身不能停用账号或撤销会话。");
        await using(var restarted=await CreateApp())
        using(var client=restarted.GetTestClient())
        using(var response=await client.PostAsJsonAsync("/api/identity/contact/recovery/complete",new CompleteContactRecovery(challenge.ChallengeId,code,"ContactNew123$","ContactNew123$")))
        {
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
            Assert.IsFalse((await response.Content.ReadAsStringAsync()).Contains("access_token",StringComparison.Ordinal));
        }
        using(var replay=await CompleteContact(challenge.ChallengeId,code))Assert.AreEqual(HttpStatusCode.BadRequest,replay.StatusCode);
        using(var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context"))
        {request.Headers.Authorization=new("Bearer",original.AccessToken);Assert.AreEqual(HttpStatusCode.Unauthorized,(await _client.SendAsync(request)).StatusCode);}
        using(var refresh=await _client.PostAsJsonAsync("/api/identity/auth/refresh",new AccountRefreshRequest(original.RefreshToken,"machine")))
            Assert.AreEqual(HttpStatusCode.BadRequest,refresh.StatusCode);
        using var login=await _client.PostAsJsonAsync("/api/identity/auth/login",new AccountLoginRequest(name,"ContactNew123$","machine"));
        Assert.AreEqual(HttpStatusCode.OK,login.StatusCode);
        var state=await Context((await login.Content.ReadFromJsonAsync<AccountTokenResponse>())!.AccessToken);
        Assert.AreEqual(id,state.Subject);Assert.AreEqual(person,state.PersonGuid);
    }

    [TestMethod]
    public async Task UnverifiedUnknownAndPrivilegedContactsHaveTheSameRecoveryReplyAndNoDelivery()
    {
        var (id,_,_,_)=await CreateUser();var unverified=NewDestination("email");await SetContact(id,"email",unverified,false);
        var (admin,_,_,_)=await CreateUser("PlatformAdministrators");var privileged=NewDestination("email");await SetContact(admin,"email",privileged,true);
        var replies=new System.Collections.Generic.List<ContactCodeResult>();
        foreach(var contact in new[]{unverified,privileged,NewDestination("email")})
        {
            replies.Add(await SendContact("recovery","email",contact));
            Assert.IsFalse(ContactDelivery.Messages.ContainsKey("recovery:email:"+contact.ToUpperInvariant()));
        }
        Assert.IsTrue(replies.All(r=>r.Message==replies[0].Message&&r.ExpiresIn==replies[0].ExpiresIn));
        await using var scope=_app.Services.CreateAsyncScope();
        Assert.AreEqual(0,await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ContactCodeChallenges.CountAsync(c=>c.UserId==id||c.UserId==admin));
    }

    [TestMethod]
    [DataRow("email")]
    [DataRow("sms")]
    public async Task RegistrationRequiresContactProofAndDoesNotConsumeItOnFailedRegistration(string channel)
    {
        var destination=NewDestination(channel);var challenge=await SendContact("registration",channel,destination);
        var code=await DeliveredCode(challenge.ChallengeId);
        using var verified=await _client.PostAsJsonAsync("/api/identity/contact/verify",new VerifyContactCode(challenge.ChallengeId,code));
        Assert.AreEqual(HttpStatusCode.OK,verified.StatusCode);
        var proof=(await verified.Content.ReadFromJsonAsync<ContactVerificationResult>())!.VerificationToken;
        var name="contact-registration-"+Guid.NewGuid().ToString("N");
        RegisterRequest Body(string password,string token)=>new(name,password,password,channel=="email"?destination:null,channel=="sms"?destination:null,
            channel=="email"?token:null,channel=="sms"?token:null);
        using(var missing=await _client.PostAsJsonAsync("/api/identity/account/register",Body(Password,"wrong-proof")))Assert.AreEqual(HttpStatusCode.BadRequest,missing.StatusCode);
        using(var weak=await _client.PostAsJsonAsync("/api/identity/account/register",Body("weak",proof)))Assert.AreEqual(HttpStatusCode.BadRequest,weak.StatusCode);
        using(var valid=await _client.PostAsJsonAsync("/api/identity/account/register",Body(Password,proof)))Assert.AreEqual(HttpStatusCode.OK,valid.StatusCode,await valid.Content.ReadAsStringAsync());
        using(var replay=await _client.PostAsJsonAsync("/api/identity/account/register",Body(Password,proof) with{UserName=name+"-other"}))Assert.AreEqual(HttpStatusCode.BadRequest,replay.StatusCode);
        await using var scope=_app.Services.CreateAsyncScope();var user=(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync(name))!;
        Assert.IsTrue(channel=="email"?user.EmailConfirmed:user.PhoneNumberConfirmed);
        Assert.AreEqual(ContactVerificationService.Normalize(channel,destination),channel=="email"?user.NormalizedEmail:user.PhoneNumber);
    }

    [TestMethod]
    public async Task ExistingCustomerCanVerifySavedContactsAndProfileEditsPreserveOnlyUnchangedVerification()
    {
        var (id,name,_,_)=await CreateUser();var email=NewDestination("email");await SetContact(id,"email",email,false);
        var token=await Login(name);
        using var send=new HttpRequestMessage(HttpMethod.Post,"/api/identity/contact/binding/send"){Content=JsonContent.Create(new BindingCodeRequest("email"))};
        send.Headers.Authorization=new("Bearer",token.AccessToken);
        using var response=await _client.SendAsync(send);Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        var challenge=(await response.Content.ReadFromJsonAsync<ContactCodeResult>())!;var code=await DeliveredCode(challenge.ChallengeId);
        using(var anonymous=await _client.PostAsJsonAsync("/api/identity/contact/verify",new VerifyContactCode(challenge.ChallengeId,code)))
            Assert.AreEqual(HttpStatusCode.BadRequest,anonymous.StatusCode);
        using(var verify=new HttpRequestMessage(HttpMethod.Post,"/api/identity/contact/verify"){Content=JsonContent.Create(new VerifyContactCode(challenge.ChallengeId,code))})
        {
            verify.Headers.Authorization=new("Bearer",token.AccessToken);Assert.AreEqual(HttpStatusCode.OK,(await _client.SendAsync(verify)).StatusCode);
        }
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsTrue((await db.Users.AsNoTracking().SingleAsync(u=>u.Id==id)).EmailConfirmed);
        async Task Save(string value)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,"/api/identity/account/profile"){Content=JsonContent.Create(new UpdateProfileRequest("New nickname",value,""))};
            request.Headers.Authorization=new("Bearer",token.AccessToken);Assert.AreEqual(HttpStatusCode.OK,(await _client.SendAsync(request)).StatusCode);
        }
        await Save(email);Assert.IsTrue((await db.Users.AsNoTracking().SingleAsync(u=>u.Id==id)).EmailConfirmed);
        await Save(NewDestination("email"));Assert.IsFalse((await db.Users.AsNoTracking().SingleAsync(u=>u.Id==id)).EmailConfirmed);
    }

    [TestMethod]
    public async Task RecoveryCodesExpireLimitAttemptsAndCannotBeUsedForAnotherPurposeOrChangedContact()
    {
        var (id,_,_,_)=await CreateUser();var email=NewDestination("email");await SetContact(id,"email",email,true);
        var challenge=await SendContact("recovery","email",email);var code=await DeliveredCode(challenge.ChallengeId);
        using(var crossPurpose=await _client.PostAsJsonAsync("/api/identity/contact/verify",new VerifyContactCode(challenge.ChallengeId,code)))Assert.AreEqual(HttpStatusCode.BadRequest,crossPurpose.StatusCode);
        for(var i=0;i<5;i++)using(var wrong=await CompleteContact(challenge.ChallengeId,"wrong"))Assert.AreEqual(HttpStatusCode.BadRequest,wrong.StatusCode);
        using(var exhausted=await CompleteContact(challenge.ChallengeId,code))Assert.AreEqual(HttpStatusCode.BadRequest,exhausted.StatusCode);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.ContactCodeChallenges.Where(c=>c.Id==challenge.ChallengeId).ExecuteUpdateAsync(u=>u.SetProperty(c=>c.FailedAttempts,0).SetProperty(c=>c.ExpiresOnUtc,DateTime.UtcNow.AddSeconds(-1)));
        using(var expired=await CompleteContact(challenge.ChallengeId,code))Assert.AreEqual(HttpStatusCode.BadRequest,expired.StatusCode);
        await db.ContactCodeChallenges.Where(c=>c.Id==challenge.ChallengeId).ExecuteUpdateAsync(u=>u.SetProperty(c=>c.ExpiresOnUtc,DateTime.UtcNow.AddMinutes(1)));
        await SetContact(id,"email",NewDestination("email"),true);
        using var changed=await CompleteContact(challenge.ChallengeId,code);Assert.AreEqual(HttpStatusCode.BadRequest,changed.StatusCode);
    }

    [TestMethod]
    public async Task UnknownOrUnavailableDeliveryNeverExposesCodesAndDoesNotDisableTheAccount()
    {
        var (id,name,_,_)=await CreateUser();var email="FAIL-"+Guid.NewGuid().ToString("N")+"@tests.invalid";await SetContact(id,"email",email,true);
        var original=await Login(name);var result=await SendContact("recovery","email",email);
        var started=DateTime.UtcNow;
        while(!ContactDelivery.Failures.ContainsKey(email.ToUpperInvariant())&&DateTime.UtcNow-started<TimeSpan.FromSeconds(3))await Task.Delay(10);
        Assert.IsTrue(ContactDelivery.Failures.ContainsKey(email.ToUpperInvariant()));
        using(var blocked=await CompleteContact(result.ChallengeId,ContactDelivery.Failures[email.ToUpperInvariant()]))Assert.AreEqual(HttpStatusCode.BadRequest,blocked.StatusCode);
        Assert.AreEqual(id,(await Context(original.AccessToken)).Subject);
        ContactDelivery.Configured=false;
        try
        {
            using var unconfigured=await _client.PostAsJsonAsync("/api/identity/contact/recovery/send",new ContactCodeRequest("email",email));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable,unconfigured.StatusCode);
            Assert.IsFalse((await unconfigured.Content.ReadAsStringAsync()).Contains(ContactDelivery.Failures[email.ToUpperInvariant()]));
        }
        finally{ContactDelivery.Configured=true;}
    }

    [TestMethod]
    public async Task ContactRequestsAreRateLimitedBeforeAnyMessageIsSent()
    {
        await using var limited=await CreateApp(2);using var client=limited.GetTestClient();
        for(var i=0;i<2;i++)using(var response=await client.PostAsJsonAsync("/api/identity/contact/registration/send",new ContactCodeRequest("email","invalid")))
            Assert.AreEqual(HttpStatusCode.BadRequest,response.StatusCode);
        using var throttled=await client.PostAsJsonAsync("/api/identity/contact/registration/send",new ContactCodeRequest("email","invalid"));
        Assert.AreEqual(HttpStatusCode.TooManyRequests,throttled.StatusCode);
    }

    [TestMethod]
    public async Task ANewRecoveryCodeInvalidatesTheOldOneAndOnlyOneConcurrentResetSucceeds()
    {
        var (id,_,_,_)=await CreateUser();var email=NewDestination("email");await SetContact(id,"email",email,true);
        var first=await SendContact("recovery","email",email);var oldCode=await DeliveredCode(first.ChallengeId);
        await using(var scope=_app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ContactCodeChallenges.Where(c=>c.Id==first.ChallengeId)
                .ExecuteUpdateAsync(u=>u.SetProperty(c=>c.CreatedOnUtc,DateTime.UtcNow.AddMinutes(-2)));
        var second=await SendContact("recovery","email",email);var code=await DeliveredCode(second.ChallengeId);
        using(var old=await CompleteContact(first.ChallengeId,oldCode))Assert.AreEqual(HttpStatusCode.BadRequest,old.StatusCode);
        var responses=await Task.WhenAll(CompleteContact(second.ChallengeId,code),CompleteContact(second.ChallengeId,code));
        try{Assert.AreEqual(1,responses.Count(r=>r.StatusCode==HttpStatusCode.OK));Assert.AreEqual(1,responses.Count(r=>r.StatusCode==HttpStatusCode.BadRequest));}
        finally{foreach(var response in responses)response.Dispose();}
    }

    [TestMethod]
    public async Task AmbiguousVerifiedContactCannotSelectOrResetEitherAccount()
    {
        var (first,_,_,_)=await CreateUser();var (second,_,_,_)=await CreateUser();
        var email=NewDestination("email");await SetContact(first,"email",email,true);await SetContact(second,"email",email,true);
        var result=await SendContact("recovery","email",email);
        Assert.IsFalse(ContactDelivery.Messages.ContainsKey("recovery:email:"+email.ToUpperInvariant()));
        using var invalid=await CompleteContact(result.ChallengeId,"12345678");Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
    }

    private static string NewDestination(string channel)=>channel=="email"?Guid.NewGuid().ToString("N")+"@tests.invalid"
        :"+86138"+Random.Shared.Next(10000000,99999999).ToString();
    private static async Task SetContact(string id,string channel,string destination,bool verified)
    {
        await using var scope=_app.Services.CreateAsyncScope();var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user=(await users.FindByIdAsync(id))!;
        if(channel=="email"){user.Email=destination;user.EmailConfirmed=verified;}else{user.PhoneNumber=destination;user.PhoneNumberConfirmed=verified;}
        Assert.IsTrue((await users.UpdateAsync(user)).Succeeded);
    }
    private static async Task<ContactCodeResult> SendContact(string purpose,string channel,string destination)
    {
        using var response=await _client.PostAsJsonAsync($"/api/identity/contact/{purpose}/send",new ContactCodeRequest(channel,destination));
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        Assert.IsTrue(response.Headers.CacheControl?.NoStore==true);
        return(await response.Content.ReadFromJsonAsync<ContactCodeResult>())!;
    }
    private static async Task<string> DeliveredCode(Guid id)
    {
        var started=DateTime.UtcNow;
        while(DateTime.UtcNow-started<TimeSpan.FromSeconds(5))
        {
            await using var scope=_app.Services.CreateAsyncScope();
            var row=await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ContactCodeChallenges.AsNoTracking().SingleAsync(c=>c.Id==id);
            if(row.Delivered)return ContactDelivery.Messages[row.Purpose+":"+row.Channel+":"+row.Destination];
            await Task.Delay(10);
        }
        Assert.Fail("Delivery worker did not confirm the test message.");return "";
    }
    private static Task<HttpResponseMessage> CompleteContact(Guid id,string code)=>_client.PostAsJsonAsync("/api/identity/contact/recovery/complete",
        new CompleteContactRecovery(id,code,"ContactNew123$","ContactNew123$"));
    private sealed class TestContactDelivery:IContactCodeDelivery
    {
        public bool Configured{get;set;}=true;
        public ConcurrentDictionary<string,string> Messages{get;}=new();
        public ConcurrentDictionary<string,string> Failures{get;}=new();
        public bool IsConfigured(string channel)=>Configured&&channel is "email" or "sms";
        public Task SendAsync(string channel,string destination,string purpose,string code,CancellationToken ct)
        {
            if(destination.StartsWith("FAIL-",StringComparison.Ordinal)){Failures[destination]=code;throw new HttpRequestException("Provider failed without exposing payload.");}
            Messages[purpose+":"+channel+":"+destination]=code;return Task.CompletedTask;
        }
    }
}
