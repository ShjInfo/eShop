namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/community-captains")]
[Authorize(Policy="PlatformAdmin")]
public sealed class CommunityCaptainCandidatesController(ApplicationDbContext db,UserManager<ApplicationUser> users):ControllerBase
{
    [HttpPost("resolve")]
    public Task<IActionResult> Resolve(CommunityCaptainCandidateRequest request,CancellationToken ct)=>db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
    {
        db.ChangeTracker.Clear();
        var subject=User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var admin=string.IsNullOrWhiteSpace(subject)?null:await users.FindByIdAsync(subject);
        if(admin is null||admin.LockoutEnd>DateTimeOffset.UtcNow||!await users.IsInRoleAsync(admin,"PlatformAdministrators")||!await users.IsInRoleAsync(admin,"Registered")||await users.IsInRoleAsync(admin,"Guests"))return (IActionResult)Forbid();
        var name=request.Username?.Trim();
        if(string.IsNullOrWhiteSpace(name)||name.Length>200)return BadRequest(new {detail="请输入已注册账号的用户名。"});
        var candidate=await users.FindByNameAsync(name);
        if(candidate is null||candidate.LockoutEnd>DateTimeOffset.UtcNow||!await users.IsInRoleAsync(candidate,"Registered")||await users.IsInRoleAsync(candidate,"Guests")||await users.IsInRoleAsync(candidate,"PlatformAdministrators"))
            return BadRequest(new {detail="未找到可任命的有效注册账号，管理员不能兼任团长。"});
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(751028901)",ct);
        var person=await new AccountIdentityDirectory(db,users).EnsureAsync(candidate,ct:ct);
        await tx.CommitAsync(ct);
        Response.Headers.CacheControl="no-store";
        return Ok(new {Id=person,Name=candidate.UserName});
    });
}
public sealed record CommunityCaptainCandidateRequest(string Username);
