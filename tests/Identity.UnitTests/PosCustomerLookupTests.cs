using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Identity.UnitTests;

[TestClass]
public sealed class PosCustomerLookupTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    public async Task PhoneLookupRequiresVerifiedRegisteredAccountAndServiceCredential()
    {
        var ct = TestContext.CancellationToken;
        var connection = Environment.GetEnvironmentVariable("ESHOP_TEST_POS_IDENTITY_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("Configure an isolated PostgreSQL connection for this test.");
        var target = new NpgsqlConnectionStringBuilder(connection) { Database = "f3_identity_" + Guid.NewGuid().ToString("N") };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(target.ConnectionString));
        services.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var key = Guid.NewGuid().ToString("N");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
            { ["PosCustomerLookup:Key"] = key }).Build();
        var controller = new PosCustomerLookupController(db, users, config)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            Assert.IsTrue((await roles.CreateAsync(new IdentityRole("Registered"))).Succeeded);
            Assert.IsTrue((await roles.CreateAsync(new IdentityRole("Guests"))).Succeeded);
            var registered = await Seed("verified", "13800000001", true, "Registered");
            await Seed("unconfirmed", "+8613800000002", false, "Registered");
            await Seed("guest", "+8613800000003", true, "Guests");
            Assert.IsInstanceOfType<UnauthorizedResult>(await Query("13800000001"));
            controller.Request.Headers["X-Pos-Customer-Key"] = key;
            Assert.AreEqual(registered, ((OkObjectResult)(await Query("+8613800000001"))).Value);
            foreach (var rejected in new[] { "13800000002", "13800000003", "13800000004" })
                Assert.IsInstanceOfType<NotFoundResult>(await Query(rejected));
        }
        finally { await db.Database.EnsureDeletedAsync(System.Threading.CancellationToken.None); }

        Task<IActionResult> Query(string phone) =>
            controller.Lookup(new PosCustomerLookupController.PosPhoneLookup(phone), ct);

        async Task<Guid> Seed(string name, string phone, bool confirmed, string role)
        {
            var user = new ApplicationUser
                            {
                UserName = name, PhoneNumber = phone, PhoneNumberConfirmed = confirmed, Name = name, LastName = "Fixture",
                CardNumber = "NOT_CONFIGURED", SecurityNumber = "000", Expiration = "12/99", CardHolderName = name
            };
            Assert.IsTrue((await users.CreateAsync(user)).Succeeded);
            Assert.IsTrue((await users.AddToRoleAsync(user, role)).Succeeded);
            var person = Guid.NewGuid();
            db.AccountPersonBindings.Add(new AccountPersonBinding { UserId = user.Id, PersonGuid = person });
            await db.SaveChangesAsync(ct);
            return person;
        }
    }
}
