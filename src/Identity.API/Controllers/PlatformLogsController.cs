namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/logs")]
[Authorize(Policy="PlatformAdmin")]
public sealed class PlatformLogsController(ApplicationDbContext db,UserManager<ApplicationUser> users):ControllerBase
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
        var total=await db.SystemLogs.CountAsync(ct);
        var rows=await (from log in db.SystemLogs.AsNoTracking()
                        join person in db.Users.AsNoTracking() on log.PersonId equals person.Id into people
                        from person in people.DefaultIfEmpty()
                        orderby log.CreatedOnUtc descending,log.Id descending
                        select new PlatformLogRow(log.Id,log.LogLevelId,log.ShortMessage,log.FullMessage,
                            log.IpAddress,log.PersonId,person==null?null:person.UserName,log.PageUrl,log.ReferrerUrl,log.CreatedOnUtc))
                        .Skip((page-1)*pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new PlatformLogPage(rows,total,page,pageSize));
    }
}

public sealed record PlatformLogPage(List<PlatformLogRow> Items,int TotalCount,int Page,int PageSize);
public sealed record PlatformLogRow(int Id,int LogLevelId,string ShortMessage,string FullMessage,
    string IpAddress,string PersonId,string UserName,string PageUrl,string ReferrerUrl,DateTime CreatedOnUtc);
