#nullable enable
using System.Security.Cryptography;
using System.Text;
using eShop.Identity.API.Data;
using eShop.Identity.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/internal/pos-customer")]
public sealed class PosCustomerLookupController(ApplicationDbContext db, UserManager<ApplicationUser> users,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Lookup(PosPhoneLookup request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (!Request.Headers.TryGetValue("X-Pos-Customer-Key", out var key) || key.Count != 1 ||
            !eShop.ServiceDefaults.PosCustomerServiceCredential.Matches(configuration, key.ToString(), DateTimeOffset.UtcNow))
            return Unauthorized();
        if (request.Phone is null || request.Phone.Length > 32)
        {
            if(request.Code is null)return BadRequest();
            var ticket=PlatformMemberTickets.Resolve(request.Code,DateTimeOffset.UtcNow);
            if(ticket is null)return NotFound();
            var state=await HttpContext.RequestServices.GetRequiredService<AccountSessionAuthority>().GetAsync(ticket.Principal,ct);
            if(state is null||state.PersonGuid!=ticket.Person||state.Roles.Contains("Guests")||!AccountPermissions.IsRegistered(state.Roles))return NotFound();
            return Ok(ticket.Person);
        }
        string normalized;
        try { normalized = ContactVerificationService.Normalize("sms", request.Phone); }
        catch (PasswordResetException) { return BadRequest(); }
        var alternate = normalized.StartsWith("+86", StringComparison.Ordinal) ? normalized[3..] : normalized;
        var matches = await db.Users.AsNoTracking()
            .Where(u => u.PhoneNumberConfirmed && (u.PhoneNumber == normalized || u.PhoneNumber == alternate))
            .Take(2).ToArrayAsync(ct);
        if (matches.Length != 1)
            return NotFound();
        var account = matches[0];
        if (account.LockoutEnd > DateTimeOffset.UtcNow || account.PasswordResetRequired || account.GuestExpiresAt.HasValue)
            return NotFound();
        var roles = await users.GetRolesAsync(account);
        if (!AccountPermissions.IsRegistered(roles) || roles.Contains("Guests") || roles.Contains(SystemAdministrator.Role))
            return NotFound();
        var person = await db.AccountPersonBindings.AsNoTracking().Where(b => b.UserId == account.Id)
            .Select(b => (Guid?)b.PersonGuid).SingleOrDefaultAsync(ct);
        return person is { } id && id != Guid.Empty ? Ok(id) : NotFound();
    }

    [HttpPost("notice")]
    [AllowAnonymous]
    public async Task<IActionResult> Notice(PosCheckoutNotice input,CancellationToken ct)
    {
        var resolved=await Lookup(new(null,input.Code),ct);
        if(resolved is not OkObjectResult)return resolved;
        return PlatformMemberTickets.Notify(input.Code,input.ShopId,input.CheckoutKey,input.ExpiresOnUtc,DateTimeOffset.UtcNow)?NoContent():BadRequest();
    }
    public sealed record PosPhoneLookup(string? Phone,string? Code=null);
    public sealed record PosCheckoutNotice(string Code,int ShopId,Guid CheckoutKey,DateTimeOffset ExpiresOnUtc);
}
