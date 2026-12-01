#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Claims;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class AccountMessagingTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ContactDirectoryUsesLivePlatformRoleAndAfterSaleRoleAndFiltersUnavailableUsers(bool administrator)
    {
        using var users=new MessagingUsers(false,true,false){ActorIsAdmin=administrator,
            PlatformContacts=[new(){Id="platform-one",UserName="platform-user"}],
            SupportContacts=[new(){Id="support-one",UserName="support-user"},new(){Id="locked",UserName="disabled",LockoutEnd=DateTimeOffset.UtcNow.AddDays(1)},
                new(){Id="guest-contact",UserName="guest"},new(){Id="unregistered",UserName="unregistered"}]};
        var context=new DefaultHttpContext();
        // The token need not contain staff roles: the directory uses the current identity database.
        context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("sub","customer"),new Claim("security_stamp","current")},"Bearer"));
        var controller=new AccountMessagingController(users){ControllerContext=new ControllerContext{HttpContext=context}};
        var result=(OkObjectResult)await controller.Contacts();var contacts=(MessagingContacts)result.Value!;
        Assert.AreEqual(administrator,contacts.CanSeePlatformUsers);
        Assert.AreEqual(administrator?1:0,contacts.PlatformUsers.Length);
        CollectionAssert.AreEqual(new[]{"support-user"},contacts.SupportUsers);
    }
    [TestMethod]
    [DataRow("recipient",false,true,false,200)]
    [DataRow("recipient",true,true,false,404)]
    [DataRow("recipient",false,false,false,404)]
    [DataRow("recipient",false,true,true,404)]
    [DataRow("missing",false,true,false,404)]
    public async Task UsernameResolutionOnlyReturnsActiveRegisteredRecipient(string name,bool disabled,bool registered,bool guest,int expected)
    {
        using var users=new MessagingUsers(false,true,false){RecipientDisabled=disabled,RecipientRegistered=registered,RecipientGuest=guest};
        var context=new DefaultHttpContext();
        context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("sub","customer"),new Claim("security_stamp","current")},"Bearer"));
        var controller=new AccountMessagingController(users){ControllerContext=new ControllerContext{HttpContext=context}};
        var result=await controller.ResolveRecipient(new(name));
        Assert.AreEqual(expected,result is ObjectResult obj?obj.StatusCode:((StatusCodeResult)result).StatusCode);
    }
    [TestMethod]
    [DataRow(false, true, false, true, 204)]
    [DataRow(true, true, false, true, 403)]
    [DataRow(false, false, false, true, 403)]
    [DataRow(false, true, true, true, 403)]
    [DataRow(false, true, false, false, 401)]
    public async Task AccessUsesLiveRegistrationLockoutAndSession(bool disabled, bool registered, bool guest, bool validStamp, int expected)
    {
        using var users = new MessagingUsers(disabled, registered, guest);
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("sub", "customer"), new Claim("security_stamp", validStamp ? "current" : "old")
        }, "Bearer"));
        var controller = new AccountMessagingController(users) { ControllerContext = new ControllerContext { HttpContext = context } };
        var result = (StatusCodeResult)await controller.Check();
        Assert.AreEqual(expected, result.StatusCode);
    }

    [TestMethod]
    [DataRow("recipient",false,true,false,200)]
    [DataRow("recipient",true,true,false,404)]
    [DataRow("recipient",false,false,false,404)]
    [DataRow("recipient",false,true,true,404)]
    [DataRow("missing",false,true,false,404)]
    public async Task StableSubjectResolutionChecksLiveRecipientStatus(string subject,bool disabled,bool registered,bool guest,int expected)
    {
        using var users=new MessagingUsers(false,true,false){RecipientDisabled=disabled,RecipientRegistered=registered,RecipientGuest=guest};
        var context=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("sub","customer"),new Claim("security_stamp","current")},"Bearer"))};
        var controller=new AccountMessagingController(users){ControllerContext=new ControllerContext{HttpContext=context}};
        var result=await controller.ResolveRecipient(new(null,subject));
        Assert.AreEqual(expected,result is ObjectResult obj?obj.StatusCode:((StatusCodeResult)result).StatusCode);
        Assert.IsInstanceOfType<BadRequestResult>(await controller.ResolveRecipient(new("recipient",subject)));
    }

    private sealed class MessagingUsers(bool disabled, bool registered, bool guest)
        : UserManager<ApplicationUser>(new UnusedStore(), Microsoft.Extensions.Options.Options.Create(new IdentityOptions()), new PasswordHasher<ApplicationUser>(),
            [], [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(), null!, NullLogger<UserManager<ApplicationUser>>.Instance)
    {
        public bool ActorIsAdmin {get;init;}
        public System.Collections.Generic.IList<ApplicationUser> PlatformContacts {get;init;}=[];
        public System.Collections.Generic.IList<ApplicationUser> SupportContacts {get;init;}=[];
        public override Task<System.Collections.Generic.IList<ApplicationUser>> GetUsersInRoleAsync(string role)=>Task.FromResult(role=="AfterSale"?SupportContacts:PlatformContacts);
        public bool RecipientDisabled {get;init;}
        public bool RecipientRegistered {get;init;}=true;
        public bool RecipientGuest {get;init;}
        public override Task<ApplicationUser?> FindByNameAsync(string name)=>Task.FromResult<ApplicationUser?>(name=="missing"?null:new ApplicationUser{Id="recipient",UserName=name,LockoutEnd=RecipientDisabled?DateTimeOffset.UtcNow.AddDays(1):null});
        public override Task<ApplicationUser?> FindByIdAsync(string id) => id=="recipient"?Task.FromResult<ApplicationUser?>(new ApplicationUser{Id=id,UserName="renamed-recipient",LockoutEnd=RecipientDisabled?DateTimeOffset.UtcNow.AddDays(1):null}):Task.FromResult<ApplicationUser?>(id=="missing"?null:new ApplicationUser
        {
            Id = id, LockoutEnd = disabled ? DateTimeOffset.UtcNow.AddDays(1) : null
        });
        public override Task<bool> IsInRoleAsync(ApplicationUser user, string role) => Task.FromResult(role switch
        {
            "Registered"=>user.Id!="unregistered"&&(user.Id=="recipient"?RecipientRegistered:registered),
            "Guests"=>user.Id=="guest-contact"||(user.Id=="recipient"?RecipientGuest:guest),
            "PlatformAdministrators"=>user.Id=="customer"&&ActorIsAdmin,
            _=>false
        });
        public override Task<string> GetSecurityStampAsync(ApplicationUser user) => Task.FromResult("current");
    }

    private sealed class UnusedStore : IUserStore<ApplicationUser>
    {
        public void Dispose() { }
        public Task<string> GetUserIdAsync(ApplicationUser u, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetUserNameAsync(ApplicationUser u, CancellationToken ct) => throw new NotSupportedException();
        public Task SetUserNameAsync(ApplicationUser u, string? name, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetNormalizedUserNameAsync(ApplicationUser u, CancellationToken ct) => throw new NotSupportedException();
        public Task SetNormalizedUserNameAsync(ApplicationUser u, string? name, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> CreateAsync(ApplicationUser u, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> UpdateAsync(ApplicationUser u, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> DeleteAsync(ApplicationUser u, CancellationToken ct) => throw new NotSupportedException();
        public Task<ApplicationUser?> FindByIdAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task<ApplicationUser?> FindByNameAsync(string name, CancellationToken ct) => throw new NotSupportedException();
    }
}
