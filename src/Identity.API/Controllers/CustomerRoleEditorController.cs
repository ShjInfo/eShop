using System.Text.Json;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/customers/{userId}/roles")]
[Authorize(Policy="PlatformAdmin")]
public sealed class CustomerRoleEditorController(ApplicationDbContext db,UserManager<ApplicationUser> users):ControllerBase
{
    private async Task<ApplicationUser> Administrator()
    {
        var id=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var actor=id is null?null:await users.FindByIdAsync(id);
        if(actor is null||actor.LockoutEnd>DateTimeOffset.UtcNow||!await users.IsInRoleAsync(actor,"PlatformAdministrators")||
            !await users.IsInRoleAsync(actor,"Registered")||await users.IsInRoleAsync(actor,"Guests"))return null;
        return actor;
    }
    [HttpGet]
    public async Task<IActionResult> Get(string userId,CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        if(await Administrator() is null)return Forbid();
        var target=await users.FindByIdAsync(userId);
        if(target is null)return NotFound(new{detail="客户账号不存在。"});
        return Ok(await Snapshot(target,ct));
    }
    private async Task<CustomerRoleEditor> Snapshot(ApplicationUser target,CancellationToken ct)=>new(target.Id,target.UserName,
        await db.AccountPersonBindings.Where(x=>x.UserId==target.Id).Select(x=>(Guid?)x.PersonGuid).SingleOrDefaultAsync(ct),
        (await users.GetRolesAsync(target)).OrderBy(x=>x,StringComparer.Ordinal).ToArray(),
        await db.Roles.AsNoTracking().Where(x=>x.Name!="Guests"&&x.Name!="CommunityCaptains").OrderBy(x=>x.Name).Select(x=>x.Name).ToArrayAsync(ct),
        string.Equals(target.UserName,SystemAdministrator.UserName,StringComparison.OrdinalIgnoreCase),null);

    [HttpPut]
    public Task<IActionResult> Put(string userId,CustomerRolesChange input,CancellationToken ct)=>db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
    {
        Response.Headers.CacheControl="no-store";db.ChangeTracker.Clear();
        if(input.Roles is null||input.ExpectedRoles is null||input.Roles.Length>32||input.ExpectedRoles.Length>32||
            string.IsNullOrWhiteSpace(input.Reason)||input.Reason.Trim().Length>500)
            return (IActionResult)BadRequest(new{detail="请选择角色并填写变更原因（1 至 500 字）。"});
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(751028915)",ct);
        var actor=await Administrator();if(actor is null)return Forbid();
        var target=await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\"={userId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if(target is null)return NotFound(new{detail="客户账号不存在。"});
        if(string.Equals(target.UserName,SystemAdministrator.UserName,StringComparison.OrdinalIgnoreCase))return BadRequest(new{detail="系统内置管理员的角色不能修改。"});
        var before=(await users.GetRolesAsync(target)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(!before.Contains("Registered")||before.Contains("Guests"))return BadRequest(new{detail="仅可编辑注册客户的角色。"});
        var options=await db.Roles.AsNoTracking().Where(x=>x.Name!=null).Select(x=>new{x.Id,x.Name}).ToArrayAsync(ct);
        if(input.Roles.Any(x=>string.IsNullOrWhiteSpace(x)||!options.Any(o=>string.Equals(o.Name,x,StringComparison.OrdinalIgnoreCase))))
            return BadRequest(new{detail="存在无效角色，请刷新后重新选择。"});
        var after=options.Where(o=>input.Roles.Contains(o.Name,StringComparer.OrdinalIgnoreCase)).Select(o=>o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(!after.Contains("Registered")||after.Contains("Guests")||after.Contains("CommunityCaptains"))return BadRequest(new{detail="注册客户为基础身份；小区团长须通过辖区任命设置，不能作为普通角色直接授予。"});
        if(target.Id==actor.Id&&!after.Contains("PlatformAdministrators"))return BadRequest(new{detail="不能撤销当前登录账号的管理员角色。"});
        if(!before.SetEquals(after))
        {
            if(!before.SetEquals(input.ExpectedRoles))return Conflict(new{detail="客户角色已被其他管理员修改，请重新打开角色编辑。"});
            var details=JsonSerializer.Serialize(new{Before=before.OrderBy(x=>x).ToArray(),After=after.OrderBy(x=>x).ToArray(),Reason=input.Reason.Trim()},
                new JsonSerializerOptions {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)});
            if(details.Length>2000)return BadRequest(new{detail="角色变更记录过长，请缩短原因。"});
            var remove=await db.UserRoles.Where(x=>x.UserId==userId).ToArrayAsync(ct);db.UserRoles.RemoveRange(remove);
            await db.SaveChangesAsync(ct);
            db.UserRoles.AddRange(options.Where(x=>after.Contains(x.Name)).Select(x=>new IdentityUserRole<string>{UserId=userId,RoleId=x.Id}));
            target.SecurityStamp=Guid.NewGuid().ToString("N");target.ConcurrencyStamp=Guid.NewGuid().ToString("N");
            await db.AccountSessions.Where(x=>x.UserId==userId&&!x.RevokedOnUtc.HasValue).ExecuteUpdateAsync(x=>x.SetProperty(v=>v.RevokedOnUtc,DateTime.UtcNow),ct);
            var person=await new AccountIdentityDirectory(db,users).EnsureAsync(target,ct:ct);
            db.AccountSecurityEvents.Add(new(){UserId=userId,ActorUserId=actor.Id,PersonGuid=person,Kind="customer_roles_changed",Allowed=true,Details=details});
            db.SystemLogs.Add(new(){LogLevelId=20,PersonId=actor.Id,ShortMessage=$"客户“{target.UserName}”角色变更",FullMessage=details,CreatedOnUtc=DateTime.UtcNow});
            await db.SaveChangesAsync(ct);
        }
        var result=await Snapshot(target,ct);await tx.CommitAsync(ct);
        return Ok(result with{Message="角色已保存，客户重新登录后使用新权限。"});
    });
}
public sealed record CustomerRolesChange(string[] Roles,string[] ExpectedRoles,string Reason);
public sealed record CustomerRoleEditor(string UserId,string Username,Guid? PersonGuid,string[] Roles,string[] Options,bool ReadOnly,string Message);
