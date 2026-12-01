using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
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
public sealed class PlatformCustomerDirectoryTests
{
    [TestMethod]
    public async Task DirectoryUsesPostgresAccountsAndCurrentAdministratorPermissions()
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_IDENTITY_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured)) Assert.Inconclusive("Set ESHOP_TEST_IDENTITY_CONNECTION for isolated PostgreSQL tests.");
        var database = "eshop_customer_directory_" + Guid.NewGuid().ToString("N");
        var masterConnection = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false }.ConnectionString;
        await using var master = new NpgsqlConnection(masterConnection);
        await master.OpenAsync();
        await using (var command = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", master)) await command.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(configured) { Database = database, Pooling = false }.ConnectionString;
            var services = new ServiceCollection().AddLogging();
            services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(connection));
            services.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            foreach (var role in new[] { "Registered", "Guests", "PlatformAdministrators" })
                db.Roles.Add(new IdentityRole { Id = role, Name = role, NormalizedName = role.ToUpperInvariant() });
            foreach (var id in new[] { "admin-pg", "customer-pg", "disabled-pg", "guest-pg", "unregistered-pg" })
                db.Users.Add(new ApplicationUser { Id = id, UserName = id, NormalizedUserName = id.ToUpperInvariant(),
                    Name = id, LastName = "", CardNumber = "", SecurityNumber = "", Expiration = "", CardHolderName = "",
                    LockoutEnd = id == "disabled-pg" ? DateTimeOffset.MaxValue : null });
            foreach (var id in new[] { "admin-pg", "customer-pg", "disabled-pg", "guest-pg" })
                db.UserRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = "Registered" });
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = "admin-pg", RoleId = "PlatformAdministrators" });
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = "guest-pg", RoleId = "Guests" });
            var person = Guid.NewGuid();
            db.AccountPersonBindings.Add(new AccountPersonBinding { UserId = "customer-pg", PersonGuid = person });
            var customer=db.Users.Local.Single(user=>user.Id=="customer-pg");
            var registeredAt=new DateTime(2026,11,1,2,3,4,DateTimeKind.Utc);
            customer.Name="测试名字";customer.LastName="测试姓氏";
            customer.Email="customer@example.test";customer.NormalizedEmail="CUSTOMER@EXAMPLE.TEST";customer.EmailConfirmed=true;
            customer.PhoneNumber="123456789";customer.PhoneNumberConfirmed=true;customer.TwoFactorEnabled=true;
            customer.LockoutEnabled=true;customer.AccessFailedCount=2;customer.MachineId="test-device";
            customer.AddressId=Guid.NewGuid();customer.RegisteredAt=registeredAt;customer.FirstActivedTime=registeredAt;
            customer.LastActivityAt=registeredAt.AddDays(1);customer.LastUsernameChangedAt=registeredAt.AddHours(1);
            customer.AccTimeSpan=TimeSpan.FromMinutes(95);customer.CardNumber="9999 8888 7777 4321";
            customer.CardHolderName="测试持卡人";customer.Expiration="12/29";customer.CardType=2;customer.SecurityNumber="987";
            customer.PasswordHash="private-password-hash";customer.SecurityStamp="private-security-stamp";customer.ConcurrencyStamp="private-concurrency-stamp";
            var disabled=db.Users.Local.Single(user=>user.Id=="disabled-pg");
            disabled.CardNumber="NOT_CONFIGURED";disabled.SecurityNumber="000";
            var seeded=db.Users.Local.Single(user=>user.Id=="admin-pg");seeded.CardNumber="XXXXXXXXXXXX1881";
            await db.SaveChangesAsync();
            var controller = new PlatformCustomerDirectoryController(db, scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>())
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", "admin-pg") }, "Test"));
            var result = (OkObjectResult)await controller.Get(CancellationToken.None);
            var page = (IdentityCustomerPage)result.Value!;
            Assert.AreEqual(3, page.TotalCount);
            var rows = page.Items.ToArray();
            Assert.AreEqual(3, rows.Length);
            Assert.AreEqual(person, rows.Single(row => row.Id == "customer-pg").PersonGuid);
            var details=rows.Single(row=>row.Id=="customer-pg");
            Assert.AreEqual("测试名字",details.Name);Assert.AreEqual("测试姓氏",details.LastName);
            Assert.AreEqual("CUSTOMER@EXAMPLE.TEST",details.NormalizedEmail);Assert.IsTrue(details.EmailConfirmed);
            Assert.AreEqual(customer.PhoneNumber,details.PhoneNumber);Assert.IsTrue(details.PhoneNumberConfirmed);
            Assert.IsTrue(details.TwoFactorEnabled);Assert.IsTrue(details.LockoutEnabled);Assert.AreEqual(2,details.AccessFailedCount);
            Assert.AreEqual(customer.AddressId,details.AddressId);Assert.AreEqual("test-device",details.MachineId);
            Assert.AreEqual(registeredAt,details.RegisteredAt);Assert.AreEqual(customer.FirstActivedTime,details.FirstActivedTime);
            Assert.AreEqual(customer.LastActivityAt,details.LastActivityAt);Assert.AreEqual(customer.LastUsernameChangedAt,details.LastUsernameChangedAt);
            Assert.AreEqual(TimeSpan.FromMinutes(95),details.AccTimeSpan);
            Assert.AreEqual("**** 4321",details.MaskedCardNumber);Assert.AreEqual("12/29",details.Expiration);
            Assert.AreEqual("测试持卡人",details.CardHolderName);Assert.AreEqual(2,details.CardType);
            Assert.IsTrue(details.HasCardSecurityNumber);Assert.IsTrue(details.HasPassword);
            Assert.IsTrue(details.HasSecurityStamp);Assert.IsTrue(details.HasConcurrencyStamp);
            CollectionAssert.AreEqual(new[]{"Registered"},details.Roles);
            var json=JsonSerializer.Serialize(details,new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using(var serialized=JsonDocument.Parse(json))
                foreach(var excluded in new[]{"passwordHash","securityStamp","concurrencyStamp","securityNumber","cardNumber"})
                    Assert.IsFalse(serialized.RootElement.TryGetProperty(excluded,out _));
            Assert.DoesNotContain("private-password-hash",json);Assert.DoesNotContain("private-security-stamp",json);
            Assert.DoesNotContain("private-concurrency-stamp",json);Assert.DoesNotContain(customer.CardNumber,json);
            Assert.IsNull(rows.Single(row => row.Id == "admin-pg").PersonGuid);
            Assert.IsFalse(rows.Single(row => row.Id == "disabled-pg").Active);
            Assert.IsNull(rows.Single(row=>row.Id=="disabled-pg").MaskedCardNumber);
            Assert.IsFalse(rows.Single(row=>row.Id=="disabled-pg").HasCardSecurityNumber);
            Assert.AreEqual("**** 1881",rows.Single(row=>row.Id=="admin-pg").MaskedCardNumber);
            Assert.AreEqual("no-store", controller.Response.Headers.CacheControl.ToString());
            db.UserRoles.Remove(await db.UserRoles.SingleAsync(role => role.UserId == "admin-pg" && role.RoleId == "PlatformAdministrators"));
            await db.SaveChangesAsync();
            Assert.IsInstanceOfType<ForbidResult>(await controller.Get(CancellationToken.None));
        }
        finally
        {
            await using var command = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", master);
            await command.ExecuteNonQueryAsync();
        }
    }
}
