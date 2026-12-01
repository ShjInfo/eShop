using System.Security.Claims;
using Duende.IdentityServer.Validation;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Identity;

namespace eShop.Identity.API.Services;

public sealed class LoginActivityValidator(UserManager<ApplicationUser> users, IHttpContextAccessor http, eShop.Identity.API.Data.ApplicationDbContext db) : ICustomTokenRequestValidator
{
    public async Task ValidateAsync(CustomTokenRequestValidationContext context)
    {
        if (context.Result.IsError) return;
        var request = context.Result.ValidatedRequest;
        if (request.GrantType != "password" && request.GrantType != "authorization_code") return;
        var id = request.Subject?.FindFirst("sub")?.Value ?? request.Subject?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(id)) return;
        var user = await users.FindByIdAsync(id);
        if (user is null) return;
        var machineId = request.Raw.Get("machine_id") ?? http.HttpContext?.Request.Headers["X-Machine-Id"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(machineId) && user.MachineId != machineId.Trim())
        {
            db.ClientLogs.Add(new ClientLog { PersonId = user.Id, LogLevelId = 20, ShortMessage = string.IsNullOrWhiteSpace(user.MachineId) ? "Machine binding" : "MachineId changed", FullMessage = machineId.Trim(), CreatedOnUtc = DateTime.UtcNow });
            user.MachineId = machineId.Trim();
        }
        user.LastActivityAt = DateTime.UtcNow;
        user.FirstActivedTime ??= user.LastActivityAt;
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) throw new InvalidOperationException("Unable to persist login activity.");
    }
}
