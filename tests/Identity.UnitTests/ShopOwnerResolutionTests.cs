#nullable enable
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Identity.UnitTests;

[TestClass]
[DoNotParallelize]
public sealed class ShopOwnerResolutionTests
{
    private static readonly string Database="eshop_owner_identity_tests_"+Guid.NewGuid().ToString("N");
    private static string _master="";
    private static ServiceProvider _services=null!;
    [ClassInitialize]
    public static async Task InitializeAsync(TestContext context)
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_IDENTITY_CONNECTION");
        if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_IDENTITY_CONNECTION to run isolated PostgreSQL owner tests.");
        _master=new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString;
        await using(var connection=new NpgsqlConnection(_master))
        {await connection.OpenAsync(context.CancellationToken);await using var command=new NpgsqlCommand($"CREATE DATABASE \"{Database}\"",connection);await command.ExecuteNonQueryAsync(context.CancellationToken);}
        var testConnection=new NpgsqlConnectionStringBuilder(configured){Database=Database}.ConnectionString;
        var services=new ServiceCollection();services.AddLogging();services.AddDbContext<ApplicationDbContext>(o=>o.UseNpgsql(testConnection,npgsql=>npgsql.EnableRetryOnFailure()));
        services.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        _services=services.BuildServiceProvider();await using var scope=_services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync(context.CancellationToken);
        var roles=scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach(var name in new[]{"Registered","Guests","ShopAdministrator","PlatformAdministrators"})Assert.IsTrue((await roles.CreateAsync(new(name))).Succeeded);
    }
    [ClassCleanup]
    public static async Task CleanupAsync()
    {
        if(_services is not null)await _services.DisposeAsync();
        if(string.IsNullOrWhiteSpace(_master))return;
        if(!System.Text.RegularExpressions.Regex.IsMatch(Database,"^eshop_owner_identity_tests_[a-f0-9]{32}$"))throw new InvalidOperationException();
        NpgsqlConnection.ClearAllPools();await using var connection=new NpgsqlConnection(_master);await connection.OpenAsync();
        await using var command=new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Database}\" WITH (FORCE)",connection);await command.ExecuteNonQueryAsync();
    }
    [TestMethod]
    public async Task BuiltInAdministratorBindingIsPersistentAndCannotTakeOwnerIdentity()
    {
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var owner = await UserAsync(users);
        var ownerPerson = Guid.NewGuid();
        Assert.IsTrue((await users.AddClaimAsync(owner, new Claim("global_person_id", ownerPerson.ToString("D")))).Succeeded);
        var admin = new ApplicationUser { UserName="admin",Name="Admin",LastName="",CardNumber="NOT_CONFIGURED",SecurityNumber="000",Expiration="12/99",CardHolderName="Admin" };
        Assert.IsTrue((await users.CreateAsync(admin)).Succeeded);
        Assert.IsTrue((await users.AddToRoleAsync(admin,"PlatformAdministrators")).Succeeded);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => eShop.Identity.API.Services.SystemAdministratorBinding.EnsureAsync(users, admin, ownerPerson));
        var adminPerson = Guid.NewGuid();
        await eShop.Identity.API.Services.SystemAdministratorBinding.EnsureAsync(users, admin, adminPerson);
        await eShop.Identity.API.Services.SystemAdministratorBinding.EnsureAsync(users, admin, adminPerson);
        var binding = (await users.GetClaimsAsync(admin)).Where(claim => claim.Type=="global_person_id").ToArray();
        Assert.HasCount(1,binding);
        Assert.AreEqual(adminPerson.ToString("D"),binding[0].Value);
        Assert.AreEqual(ownerPerson.ToString("D"),(await users.GetClaimsAsync(owner)).Single(claim=>claim.Type=="global_person_id").Value);
        Assert.IsFalse(await users.IsInRoleAsync(owner,"PlatformAdministrators"));
    }

    private static async Task<ApplicationUser> UserAsync(UserManager<ApplicationUser> users,bool administrator=false)
    {
        var name="owner-test-"+Guid.NewGuid().ToString("N");
        var user=new ApplicationUser{UserName=name,Name=name,LastName="",CardNumber="NOT_CONFIGURED",SecurityNumber="000",Expiration="12/99",CardHolderName=name};
        Assert.IsTrue((await users.CreateAsync(user)).Succeeded);Assert.IsTrue((await users.AddToRoleAsync(user,"Registered")).Succeeded);
        if(administrator)Assert.IsTrue((await users.AddToRoleAsync(user,"PlatformAdministrators")).Succeeded);
        return user;
    }
    private static ShopOwnerAuthorizationController Controller(IServiceProvider services,string actor)
        =>new(services.GetRequiredService<UserManager<ApplicationUser>>(),services.GetRequiredService<ApplicationDbContext>())
        {ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("sub",actor)},"test"))}}};
    [TestMethod]
    public async Task ResolutionIsStableAndOnlyAuthorizationGrantsShopRole()
    {
        await using var scope=_services.CreateAsyncScope();var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var actor=await UserAsync(users,true);var owner=await UserAsync(users);var controller=Controller(scope.ServiceProvider,actor.Id);
        var first=(ResolvedShopOwner)((OkObjectResult)await controller.ResolveOwner(owner.Id,CancellationToken.None)).Value!;
        var second=(ResolvedShopOwner)((OkObjectResult)await controller.ResolveOwner(owner.Id,CancellationToken.None)).Value!;
        Assert.AreEqual(first.GlobalPersonId,second.GlobalPersonId);Assert.AreEqual(owner.UserName,first.UserName);
        Assert.IsFalse(await users.IsInRoleAsync(owner,"ShopAdministrator"));Assert.IsFalse(await users.IsInRoleAsync(owner,"PlatformAdministrators"));
        Assert.AreEqual(1,(await users.GetClaimsAsync(owner)).Count(x=>x.Type=="global_person_id"));
        Assert.IsInstanceOfType<OkObjectResult>(await controller.AuthorizeOwner(owner.Id,new(first.GlobalPersonId),CancellationToken.None));
        Assert.IsTrue(await users.IsInRoleAsync(owner,"ShopAdministrator"));Assert.IsFalse(await users.IsInRoleAsync(owner,"PlatformAdministrators"));
    }
    [TestMethod]
    public async Task ResolutionNeverTransfersAdministratorBindingAndRejectsConflictingOrDisabledOwners()
    {
        await using var scope=_services.CreateAsyncScope();var users=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var actor=await UserAsync(users,true);var adminPerson=Guid.NewGuid();await users.AddClaimAsync(actor,new("global_person_id",adminPerson.ToString("N")));
        var owner=await UserAsync(users);var controller=Controller(scope.ServiceProvider,actor.Id);
        var resolved=(ResolvedShopOwner)((OkObjectResult)await controller.ResolveOwner(owner.Id,CancellationToken.None)).Value!;
        Assert.AreNotEqual(adminPerson,resolved.GlobalPersonId);Assert.AreEqual(adminPerson.ToString("N"),(await users.GetClaimsAsync(actor)).Single(x=>x.Type=="global_person_id").Value);
        var conflicting=await UserAsync(users);await users.AddClaimAsync(conflicting,new("global_person_id",adminPerson.ToString("D")));
        Assert.IsInstanceOfType<ConflictObjectResult>(await controller.ResolveOwner(conflicting.Id,CancellationToken.None));
        owner.LockoutEnd=DateTimeOffset.UtcNow.AddDays(1);await users.UpdateAsync(owner);
        Assert.IsInstanceOfType<BadRequestObjectResult>(await controller.ResolveOwner(owner.Id,CancellationToken.None));
        var ordinary=await UserAsync(users);Assert.IsInstanceOfType<ForbidResult>(await Controller(scope.ServiceProvider,ordinary.Id).ResolveOwner(conflicting.Id,CancellationToken.None));
    }
    [TestMethod]
    public async Task ConcurrentResolutionCreatesOnlyOnePersonClaim()
    {
        await using var setup=_services.CreateAsyncScope();var users=setup.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();var actor=await UserAsync(users,true);var owner=await UserAsync(users);
        async Task<Guid> Resolve()
        {await using var scope=_services.CreateAsyncScope();return ((ResolvedShopOwner)((OkObjectResult)await Controller(scope.ServiceProvider,actor.Id).ResolveOwner(owner.Id,CancellationToken.None)).Value!).GlobalPersonId;}
        var ids=await Task.WhenAll(Resolve(),Resolve());Assert.AreEqual(ids[0],ids[1]);Assert.AreEqual(1,(await users.GetClaimsAsync(owner)).Count(x=>x.Type=="global_person_id"));
    }
}
