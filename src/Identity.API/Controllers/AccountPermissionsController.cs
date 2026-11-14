namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/role-permissions")]
[Authorize(Policy="PlatformAdmin")]
public sealed class AccountPermissionsController(ApplicationDbContext db,RoleManager<IdentityRole> roles):ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        return Ok(await (from grant in db.AccountRolePermissions.AsNoTracking() join role in db.Roles on grant.RoleId equals role.Id
            orderby role.Name,grant.Scope select new{roleId=role.Id,roleName=role.Name,scope=grant.Scope}).ToListAsync(ct));
    }

    [HttpPut("{roleId}")]
    public Task<IActionResult> Set(string roleId,SetRolePermissionsRequest request,CancellationToken ct)
    {
        var attempted=false;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            if(attempted)db.ChangeTracker.Clear();attempted=true;
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var role=await roles.FindByIdAsync(roleId);if(role is null)return (IActionResult)NotFound();
            var scopes=request.Scopes?.Distinct(StringComparer.Ordinal).ToArray()??Array.Empty<string>();
            if(scopes.Any(scope=>!DatabaseAccountPermissions.KnownScopes.Contains(scope)))return BadRequest("存在未知授权范围。");
            if(role.Name==SystemAdministrator.Role&&!scopes.Contains("platform-admin"))return BadRequest("系统管理员角色必须保留平台管理权限。");
            await db.AccountRolePermissions.Where(x=>x.RoleId==roleId).ExecuteDeleteAsync(ct);
            db.AccountRolePermissions.AddRange(scopes.Select(scope=>new AccountRolePermission{RoleId=roleId,Scope=scope}));
            db.AccountSecurityEvents.Add(new(){ActorUserId=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                Kind="role_permissions_changed",Allowed=true,Details=$"role={roleId}; scopes={string.Join(',',scopes)}"});
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return Ok();
        });
    }
}

public sealed record SetRolePermissionsRequest(string[] Scopes);
