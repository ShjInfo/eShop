using System.Security.Claims;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Validation;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Identity;

namespace eShop.Identity.API.Services;

public sealed class GuestGrantValidator(UserManager<ApplicationUser> userManager) : IExtensionGrantValidator
{
    public string GrantType => "guest";

    public async Task ValidateAsync(ExtensionGrantValidationContext context)
    {
        var machineId = context.Request.Raw.Get("machine_id")?.Trim();
        if (string.IsNullOrWhiteSpace(machineId)) machineId = "unidentified";
        // The compatibility grant must not turn a public request id into a login secret.
        var guestId = Guid.NewGuid().ToString("D");
        var guest = new ApplicationUser
        {
            UserName = $"guest-{guestId}", Email = $"{guestId}@guest.local", EmailConfirmed = false,
            Name = "Guest", LastName = string.Empty, CardHolderName = "Guest", CardNumber = "NOT_CONFIGURED",
            SecurityNumber = "000", Expiration = "12/99", PhoneNumber = "00000000000"
            , MachineId = machineId, LastActivityAt = DateTime.UtcNow, FirstActivedTime = DateTime.UtcNow, GuestExpiresAt = DateTime.UtcNow.AddDays(3)
        };
        var createResult = await userManager.CreateAsync(guest);
        if (!createResult.Succeeded)
        {
            context.Result = new GrantValidationResult(TokenRequestErrors.InvalidGrant, createResult.Errors.First().Description);
            return;
        }
        var roleResult = await userManager.AddToRoleAsync(guest, "Guests");
        if (!roleResult.Succeeded)
        {
            context.Result = new GrantValidationResult(TokenRequestErrors.InvalidGrant, roleResult.Errors.First().Description);
            return;
        }
        // The database is the single source of truth. Token claims are only
        // projected from the roles persisted by ASP.NET Identity.
        var roles = await userManager.GetRolesAsync(guest);
        context.Result = new GrantValidationResult(
            subject: guest.Id,
            authenticationMethod: "guest",
            claims: new[]
            {
                new Claim("guest", "true"),
                new Claim("person_guid", guest.Id),
                new Claim("machine_id", machineId),
                new Claim("guest", "true")
            }.Concat(roles.Select(role => new Claim("role", role))));
    }
}

