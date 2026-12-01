using eShop.Identity.API.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/applicant-names")]
[Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformApplicantDirectoryController(UserManager<ApplicationUser> users, ApplicationDbContext db) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> GetNames(string[] subjects, CancellationToken ct)
    {
        var actorId = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var actor = string.IsNullOrWhiteSpace(actorId) ? null : await users.FindByIdAsync(actorId);
        if (actor is null || !await users.IsInRoleAsync(actor, "PlatformAdministrators")) return Forbid();
        if (subjects.Length > 200 || subjects.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 200)) return BadRequest();
        Response.Headers.CacheControl = "no-store";
        var ids = subjects.Distinct().ToArray();
        var rows = await db.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.UserName }).ToListAsync(ct);
        return Ok(rows.ToDictionary(user => user.Id, user => user.UserName ?? user.Id));
    }
}
