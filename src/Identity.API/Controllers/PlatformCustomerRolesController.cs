namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/customers/roles")]
[Authorize(Policy="PlatformAdmin")]
public sealed class PlatformCustomerRolesController(ApplicationDbContext db,UserManager<ApplicationUser> users):ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        var actorId=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var actor=string.IsNullOrWhiteSpace(actorId)?null:await users.FindByIdAsync(actorId);
        if(actor is null||actor.LockoutEnd>DateTimeOffset.UtcNow||!await users.IsInRoleAsync(actor,"PlatformAdministrators")
            ||!await users.IsInRoleAsync(actor,"Registered")||await users.IsInRoleAsync(actor,"Guests"))return Forbid();
        var roles=await db.Roles.AsNoTracking().OrderBy(role=>role.Name).ThenBy(role=>role.Id)
            .Select(role=>new IdentityCustomerRoleSummary(role.Id,role.Name,role.NormalizedName,
                db.UserRoles.Count(member=>member.RoleId==role.Id))).ToListAsync(ct);
        return Ok(roles);
    }
}
public sealed record IdentityCustomerRoleSummary(string Id,string Name,string NormalizedName,int MemberCount);
