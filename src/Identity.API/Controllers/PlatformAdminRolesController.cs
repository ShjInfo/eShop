using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/users")]
[Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformAdminRolesController(UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles,ApplicationDbContext db) : ControllerBase
{
    [HttpPut("{userId}/roles")]
    public Task<IActionResult> SetRoles(string userId, SetRolesRequest request,CancellationToken ct=default)
    {
        var attempted=false;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            if(attempted)db.ChangeTracker.Clear();attempted=true;
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var result=await SetRolesCore(userId,request);
            if(result is OkObjectResult)
            {
                db.AccountSecurityEvents.Add(new(){UserId=(await users.FindByIdAsync(userId)??await users.FindByNameAsync(userId))!.Id,
                    ActorUserId=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value,Kind="roles_changed",Allowed=true,
                    Details=string.Join(',',request.Roles??Array.Empty<string>())});
                await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            }
            return result;
        });
    }

    private async Task<IActionResult> SetRolesCore(string userId, SetRolesRequest request)
    {
        var user = await users.FindByIdAsync(userId) ?? await users.FindByNameAsync(userId);
        if (user is null) return NotFound("客户不存在");
        var requested = request.Roles?.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? Array.Empty<string>();
        if(requested.Contains("Guests",StringComparer.OrdinalIgnoreCase)&&requested.Length>1)return BadRequest("Guests 不能与注册客户或管理角色同时授予。");
        if (string.Equals(user.UserName, "admin", StringComparison.OrdinalIgnoreCase) && !requested.Contains("PlatformAdministrators", StringComparer.OrdinalIgnoreCase))
            return BadRequest("系统平台管理员必须保留 PlatformAdministrators 角色");
        if (requested.Any(role => !string.Equals(role, "Guests", StringComparison.OrdinalIgnoreCase)) &&
            !requested.Contains("Registered", StringComparer.OrdinalIgnoreCase))
            return BadRequest("除 Guests 外，其他角色必须以 Registered 为基础");
        foreach (var role in requested) if (!await roles.RoleExistsAsync(role)) return BadRequest($"角色不存在：{role}");
        var current = await users.GetRolesAsync(user);
        var remove = current.Except(requested, StringComparer.OrdinalIgnoreCase).ToArray();
        var add = requested.Except(current, StringComparer.OrdinalIgnoreCase).ToArray();
        if (remove.Length > 0 && !(await users.RemoveFromRolesAsync(user, remove)).Succeeded) return Conflict("角色变更冲突，请刷新后重试。");
        if (add.Length > 0 && !(await users.AddToRolesAsync(user, add)).Succeeded) return Conflict("角色变更冲突，请刷新后重试。");
        return Ok(new { userId = user.Id, roles = await users.GetRolesAsync(user) });
    }
}

public sealed record SetRolesRequest(string[] Roles);
