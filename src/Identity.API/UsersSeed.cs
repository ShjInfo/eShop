
namespace eShop.Identity.API;

public class UsersSeed(
    ILogger<UsersSeed> logger,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    IConfiguration configuration,AccountIdentityDirectory directory,DatabaseAccountPermissions permissions) : IDbSeeder<ApplicationDbContext>
{
    public async Task SeedAsync(ApplicationDbContext context)
    {
        var validationSecret = configuration["Identity:IntrospectionSecret"];
        if (!string.IsNullOrWhiteSpace(validationSecret))
        {
            var hash = validationSecret.Sha256();
            var credential = await context.ApiValidationCredentials.FindAsync("account-validation");
            if (credential is null || credential.SecretHash != hash)
            {
                if (credential is null) context.ApiValidationCredentials.Add(new() { Name = "account-validation", SecretHash = hash, Active = true });
                else credential.SecretHash = hash;
                context.AccountSecurityEvents.Add(new() { Kind = "api_credential_provisioned", Allowed = true, Details = "account-validation" });
                await context.SaveChangesAsync();
            }
        }
        // 默认口令演示账号（alice/bob）仅在显式开发开关开启时播种；生产不再创建固定口令账号（WK-20261208-06）。
        var devEndpoints = eShop.ServiceDefaults.Extensions.DevEndpointsEnabled(configuration);
        var alice = await userManager.FindByNameAsync("alice");

        if (alice == null && devEndpoints)
        {
            alice = new ApplicationUser
            {
                UserName = "alice",
                Email = "AliceSmith@email.com",
                EmailConfirmed = true,
                CardHolderName = "Alice Smith",
                CardNumber = "XXXXXXXXXXXX1881",
                CardType = 1,
                Expiration = "12/24",
                Id = Guid.NewGuid().ToString(),
                LastName = "Smith",
                Name = "Alice",
                PhoneNumber = "1234567890",
                SecurityNumber = "123"
            };

            var result = await userManager.CreateAsync(alice, "Pass123$");

            if (!result.Succeeded)
            {
                throw new Exception(result.Errors.First().Description);
            }

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("alice created");
            }
        }

        else
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("alice already exists");
            }
        }

        var bob = await userManager.FindByNameAsync("bob");

        if (bob == null && devEndpoints)
        {
            bob = new ApplicationUser
            {
                UserName = "bob",
                Email = "BobSmith@email.com",
                EmailConfirmed = true,
                CardHolderName = "Bob Smith",
                CardNumber = "XXXXXXXXXXXX1881",
                CardType = 1,
                Expiration = "12/24",
                Id = Guid.NewGuid().ToString(),
                LastName = "Smith",
                Name = "Bob",
                PhoneNumber = "1234567890",
                SecurityNumber = "456"
            };

            var result = await userManager.CreateAsync(bob, "Pass123$");

            if (!result.Succeeded)
            {
                throw new Exception(result.Errors.First().Description);
            }

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("bob created");
            }
        }
        else
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("bob already exists");
            }
        }

        if (alice != null && !string.Equals(alice.Name, "Alice", StringComparison.Ordinal))
        {
            alice.Name = "Alice";
            var updateResult = await userManager.UpdateAsync(alice);
            if (!updateResult.Succeeded)
                throw new InvalidOperationException(updateResult.Errors.First().Description);
        }
        // Initial demo-account cleanup must not overwrite a later administrator role decision.
        if(alice != null && !await context.AccountSecurityEvents.AnyAsync(x=>x.UserId==alice.Id&&x.Kind=="customer_roles_changed"))await RemovePlatformAdminRoleAsync(alice);
        if(bob != null && !await context.AccountSecurityEvents.AnyAsync(x=>x.UserId==bob.Id&&x.Kind=="customer_roles_changed"))await RemovePlatformAdminRoleAsync(bob);
        foreach (var role in new[] { "Administrators", "ShopAdministrator", "Forum Moderators", "Registered", "Guests", "Vendors", "SalesManager", "AfterSale", "Accountant", "Cashier", "PlatformBuyers", "PlatformProcurementFinance", "PlatformAdministrators", "Investors", "PlatformLedgerReaders" })
            await EnsureRoleAsync(role);
        var admin = await EnsureSystemAdminAsync();
        if (alice != null) await EnsureUserRoleAsync(alice, "Registered");
        if (bob != null) await EnsureUserRoleAsync(bob, "Registered");
        if (admin != null)
        {
            await EnsurePlatformAdminRoleAsync(admin);
            await EnsureUserRoleAsync(admin, "Registered");
            await Services.SystemAdministratorBinding.EnsureAsync(userManager, admin,
                eShop.ServiceDefaults.SystemAdministrator.GetPersonGuid(configuration));
        }

        await SeedShopOwnersAsync();
        if (admin != null) await directory.EnsureAsync(admin,eShop.ServiceDefaults.SystemAdministrator.GetPersonGuid(configuration));
    }

    private async Task EnsurePlatformAdminRoleAsync(ApplicationUser user)
    {
        const string roleName = "PlatformAdministrators";
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            var roleResult = await roleManager.CreateAsync(new IdentityRole(roleName));
            if (!roleResult.Succeeded)
                throw new InvalidOperationException(roleResult.Errors.First().Description);
        }

        if (!await userManager.IsInRoleAsync(user, roleName))
        {
            var result = await userManager.AddToRoleAsync(user, roleName);
            if (!result.Succeeded)
                throw new InvalidOperationException(result.Errors.First().Description);
        }
    }

    private async Task EnsureRoleAsync(string roleName)
    {
        if (await roleManager.RoleExistsAsync(roleName)) return;
        var createdRole=new IdentityRole(roleName);
        var result = await roleManager.CreateAsync(createdRole);
        if (!result.Succeeded) throw new InvalidOperationException(result.Errors.First().Description);
        await permissions.InitializeNewRoleAsync(createdRole);
    }

    private async Task EnsureUserRoleAsync(ApplicationUser user, string roleName)
    {
        if (!await userManager.IsInRoleAsync(user, roleName))
        {
            var result = await userManager.AddToRoleAsync(user, roleName);
            if (!result.Succeeded) throw new InvalidOperationException(result.Errors.First().Description);
        }
        if (roleName == "Registered" && await userManager.IsInRoleAsync(user, "Guests"))
        {
            var result = await userManager.RemoveFromRoleAsync(user, "Guests");
            if (!result.Succeeded) throw new InvalidOperationException(result.Errors.First().Description);
        }
        if (roleName == "Registered" && user.GuestExpiresAt.HasValue)
        {
            user.GuestExpiresAt = null;
            var result = await userManager.UpdateAsync(user);
            if (!result.Succeeded) throw new InvalidOperationException(result.Errors.First().Description);
        }
    }

    private async Task RemovePlatformAdminRoleAsync(ApplicationUser user)
    {
        const string roleName = "PlatformAdministrators";
        if (await userManager.IsInRoleAsync(user, roleName))
        {
            var result = await userManager.RemoveFromRoleAsync(user, roleName);
            if (!result.Succeeded)
                throw new InvalidOperationException(result.Errors.First().Description);
        }
    }

    private async Task<ApplicationUser> EnsureSystemAdminAsync()
    {
        var admin = await userManager.FindByNameAsync("admin");
        // 生产不再新建固定口令管理员；已有管理员继续维护角色与绑定（WK-20261208-06）。
        if (admin is null && eShop.ServiceDefaults.Extensions.DevEndpointsEnabled(configuration))
        {
            admin = new ApplicationUser
            {
                UserName = "admin", Email = "admin@localhost", EmailConfirmed = true,
                Name = "Admin", LastName = string.Empty,
                CardHolderName = "Admin", CardNumber = "NOT_CONFIGURED", SecurityNumber = "000",
                Expiration = "12/99", PhoneNumber = "00000000000"
            };
            var result = await userManager.CreateAsync(admin, "Pass123$");
            if (!result.Succeeded) throw new InvalidOperationException(result.Errors.First().Description);
        }
        return admin;
    }

    private async Task SeedShopOwnersAsync()
    {
        var bindings = configuration.GetSection("ShopOwnerBindings").GetChildren().ToArray();
        foreach (var binding in bindings)
        {
            var options = new ShopOwnerSeedOptions();
            binding.Bind(options);
            if (options.Enabled)
                await SeedShopOwnerAsync(options);
        }
    }

    private async Task SeedShopOwnerAsync(ShopOwnerSeedOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.UserName)
            || string.IsNullOrWhiteSpace(options.InitialPassword)
            || options.GlobalPersonId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "ShopOwnerSeed requires UserName, InitialPassword and a non-empty GlobalPersonId.");
        }

        var owner = await userManager.FindByNameAsync(options.UserName);
        if (owner is null)
        {
            owner = new ApplicationUser
            {
                UserName = options.UserName,
                Email = options.Email,
                EmailConfirmed = true,
                CardHolderName = options.DisplayName,
                CardNumber = "NOT_CONFIGURED",
                CardType = 0,
                Expiration = "12/99",
                Id = Guid.NewGuid().ToString(),
                LastName = string.Empty,
                Name = options.DisplayName,
                SecurityNumber = "000"
            };

            var createResult = await userManager.CreateAsync(owner, options.InitialPassword);
            if (!createResult.Succeeded)
                throw new InvalidOperationException(createResult.Errors.First().Description);
        }

        await EnsureUserRoleAsync(owner, "Registered");
        await EnsureUserRoleAsync(owner, "ShopAdministrator");
        var ownerClaims = await userManager.GetClaimsAsync(owner);
        var existingBindings = ownerClaims.Where(claim => claim.Type == "global_person_id").ToArray();
        var expectedBinding = options.GlobalPersonId.ToString("D");
        var boundUsers = await userManager.GetUsersForClaimAsync(new Claim("global_person_id", expectedBinding));
        if (boundUsers.Any(user => user.Id != owner.Id))
        {
            // An administrator may have deliberately transferred this binding since seeding.
            // Startup must never reclaim an identity from another account.
            logger.LogWarning("Skipped shop owner seed binding because the platform person is already associated with another account.");
            return;
        }
        if (existingBindings.Length == 1
            && string.Equals(existingBindings[0].Value, expectedBinding, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (existingBindings.Length != 0)
        {
            logger.LogWarning("Skipped shop owner seed binding because the account already has a person association. Startup must preserve approved owner identities.");
            return;
        }

        var addResult = await userManager.AddClaimAsync(
            owner,
            new Claim("global_person_id", expectedBinding));
        if (!addResult.Succeeded)
            throw new InvalidOperationException(addResult.Errors.First().Description);

        logger.LogInformation(
            "Shop owner identity {UserName} is bound to global person {GlobalPersonId}.",
            options.UserName,
            options.GlobalPersonId);
    }

    private sealed class ShopOwnerSeedOptions
    {
        public bool Enabled { get; set; }
        public string UserName { get; set; } = string.Empty;
        public string InitialPassword { get; set; } = string.Empty;
        public Guid GlobalPersonId { get; set; }
        public string Email { get; set; } = "shop-owner@localhost";
        public string DisplayName { get; set; } = "店主";
    }
}

