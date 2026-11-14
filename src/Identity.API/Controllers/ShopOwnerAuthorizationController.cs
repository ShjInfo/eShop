using System.Security.Claims;
using eShop.Identity.API.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/shop-owners")]
[Authorize(Policy = "PlatformAdmin")]
public sealed class ShopOwnerAuthorizationController(UserManager<ApplicationUser> users, ApplicationDbContext db) : ControllerBase
{
    [HttpPost("{subject}/resolve")]
    public Task<IActionResult> ResolveOwner(string subject,CancellationToken ct)
        => ExecuteOwnerTransactionAsync(()=>ResolveOwnerCoreAsync(subject,ct),ct);

    private async Task<IActionResult> ResolveOwnerCoreAsync(string subject,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(751028901)",ct);
        var actorId=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var actor=string.IsNullOrWhiteSpace(actorId)?null:await users.FindByIdAsync(actorId);
        if(actor is null||actor.LockoutEnd>DateTimeOffset.UtcNow||!await users.IsInRoleAsync(actor,"PlatformAdministrators"))return Forbid();
        var owner=await users.FindByIdAsync(subject);
        if(owner is null||owner.LockoutEnd>DateTimeOffset.UtcNow||!await users.IsInRoleAsync(owner,"Registered")||await users.IsInRoleAsync(owner,"Guests"))
            return BadRequest(new{detail="申请人不是可开店的有效注册客户。"});
        Guid person;
        try { person=await new AccountIdentityDirectory(db,users).EnsureAsync(owner,ct:ct); }
        catch(InvalidOperationException){return Conflict(new{detail="申请人已有其他人员关联，不能自动转移。"});}
        await transaction.CommitAsync(ct);
        return Ok(new ResolvedShopOwner(person,owner.UserName));
    }
    [HttpGet("{subject}")]
    public async Task<IActionResult> ValidateOwner(string subject, [FromQuery] Guid globalPersonId, CancellationToken ct)
        => await ValidateBindingAsync(subject, globalPersonId, ct) ?? NoContent();

    private async Task<IActionResult> ValidateBindingAsync(string subject, Guid globalPersonId, CancellationToken ct)
    {
        var actorId = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var actor = string.IsNullOrWhiteSpace(actorId) ? null : await users.FindByIdAsync(actorId);
        if (actor is null || actor.LockoutEnd>DateTimeOffset.UtcNow || !await users.IsInRoleAsync(actor, "PlatformAdministrators")) return Forbid();
        if (globalPersonId == Guid.Empty) return BadRequest(new { detail = "店主平台人员 ID 无效。" });
        var owner = await users.FindByIdAsync(subject);
        if (owner is null || owner.LockoutEnd>DateTimeOffset.UtcNow || !await users.IsInRoleAsync(owner, "Registered") || await users.IsInRoleAsync(owner, "Guests"))
            return BadRequest(new { detail = "申请人不是有效的注册客户。" });
        var binding = globalPersonId.ToString("D");
        var canonical=await db.AccountPersonBindings.AsNoTracking().SingleOrDefaultAsync(x=>x.UserId==subject,ct);
        if(canonical is not null&&canonical.PersonGuid!=globalPersonId)return Conflict(new{detail="申请人已有不同的统一人员身份。"});
        if (await IsBoundElsewhereAsync(subject,globalPersonId,ct))
            return Conflict(new { detail = "该平台人员已绑定其他登录账号。" });
        var claims = await users.GetClaimsAsync(owner);
        if (claims.Any(x => x.Type == "global_person_id" && (!Guid.TryParse(x.Value,out var person)||person!=globalPersonId)))
            return Conflict(new { detail = "申请人已绑定其他平台人员，不能通过审核更换身份。" });
        return null;
    }

    private Task<IActionResult> ExecuteOwnerTransactionAsync(Func<Task<IActionResult>> action,CancellationToken ct)
    {
        var attempted=false;
        // Aspire enables Npgsql retries. The strategy must own the entire explicit transaction.
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            ct.ThrowIfCancellationRequested();
            if(attempted)db.ChangeTracker.Clear();
            attempted=true;
            return await action();
        });
    }

    private async Task<bool> IsBoundElsewhereAsync(string subject,Guid person,CancellationToken ct)
    {
        var values=await db.UserClaims.AsNoTracking().Where(x=>x.ClaimType=="global_person_id"&&x.UserId!=subject).Select(x=>x.ClaimValue).ToListAsync(ct);
        return values.Any(value=>Guid.TryParse(value,out var existing)&&existing==person);
    }

    [HttpPut("{subject}")]
    public Task<IActionResult> AuthorizeOwner(string subject,ShopOwnerBindingRequest request,CancellationToken ct)
        => ExecuteOwnerTransactionAsync(()=>AuthorizeOwnerCoreAsync(subject,request,ct),ct);

    private async Task<IActionResult> AuthorizeOwnerCoreAsync(string subject,ShopOwnerBindingRequest request,CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize binding changes by both subject and Person, including different-person races.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(751028901)", ct);
        var invalid = await ValidateBindingAsync(subject, request.GlobalPersonId, ct);
        if (invalid is not null) return invalid;
        var owner = await users.FindByIdAsync(subject);
        try { await new AccountIdentityDirectory(db,users).EnsureAsync(owner,request.GlobalPersonId,ct); }
        catch(InvalidOperationException){return Conflict(new{detail="店主已有不同人员身份，不能改绑。"});}
        var role = await users.AddToRoleAsync(owner, "ShopAdministrator");
        if (!role.Succeeded && !await users.IsInRoleAsync(owner, "ShopAdministrator"))
            return BadRequest(new { detail = "店铺管理员角色授权失败。" });
        db.AccountSecurityEvents.Add(new(){UserId=owner.Id,PersonGuid=request.GlobalPersonId,
            ActorUserId=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value,Kind="shop_owner_authorized",Allowed=true,Details="ShopAdministrator"});
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(new { subject, globalPersonId = request.GlobalPersonId });
    }
}

public sealed record ShopOwnerBindingRequest(Guid GlobalPersonId);
public sealed record ResolvedShopOwner(Guid GlobalPersonId,string UserName);
