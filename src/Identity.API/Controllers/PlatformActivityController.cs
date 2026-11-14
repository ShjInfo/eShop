namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/activity-logs")]
[Authorize(Policy="PlatformAdmin")]
public sealed class PlatformActivityController(ApplicationDbContext db,UserManager<ApplicationUser> users):ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct,int page=1,int pageSize=50)
    {
        Response.Headers.CacheControl="no-store";
        var actorId=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var actor=string.IsNullOrWhiteSpace(actorId)?null:await users.FindByIdAsync(actorId);
        if(actor is null||actor.LockoutEnd>DateTimeOffset.UtcNow||!await users.IsInRoleAsync(actor,"PlatformAdministrators")
            ||!await users.IsInRoleAsync(actor,"Registered")||await users.IsInRoleAsync(actor,"Guests"))return Forbid();
        if(page<1||pageSize<1||pageSize>100||page>int.MaxValue/pageSize)
            return BadRequest(new{detail="分页参数无效，每页最多 100 条。"});
        var total=await db.ActivityLogs.CountAsync(ct);
        var rows=await (from log in db.ActivityLogs.AsNoTracking()
                        join type in db.ActivityLogTypes.AsNoTracking() on log.ActivityLogTypeId equals type.Id
                        join person in db.Users.AsNoTracking() on log.PersonId equals person.Id
                        orderby log.CreatedOnUtc descending,log.Id descending
                        select new PlatformActivityRow(log.Id,log.ActivityLogTypeId,type.SystemKeyword,type.Name,
                            log.PersonId,log.ActorName??person.UserName,log.Comment,log.CreatedOnUtc,log.OperationId,
                            log.UserId,log.UserName,log.PersonGuid,log.OldActive,log.NewActive,log.Reason))
                        .Skip((page-1)*pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new PlatformActivityPage(rows,total,page,pageSize));
    }
}

public sealed record PlatformActivityPage(List<PlatformActivityRow> Items,int TotalCount,int Page,int PageSize);
public sealed record PlatformActivityRow(int Id,int ActivityLogTypeId,string SystemKeyword,string ActivityName,
    string PersonId,string ActorName,string Comment,DateTime CreatedOnUtc,Guid OperationId,
    string UserId,string UserName,Guid? PersonGuid,bool? OldActive,bool? NewActive,string Reason);
