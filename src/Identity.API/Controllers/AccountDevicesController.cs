using System.Text.Json;
using eShop.Accounts;

namespace eShop.Identity.API.Controllers;

[ApiController,Authorize]
[Route("api/identity/sessions")]
public sealed class AccountDevicesController(ApplicationDbContext db,AccountSessionAuthority authority,
    IServerSideSessionStore store,PersistentAccountSessions sessions):ControllerBase
{
    private string CurrentSession=>User.FindFirst(AccountPermissions.SessionClaim)?.Value??User.FindFirst("sid")?.Value;
    private async Task<AccountAuthorityState> AccountAsync(CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        var state=await authority.GetAsync(User,ct);
        return state is not null&&AccountPermissions.IsRegistered(state.Roles)&&!string.IsNullOrWhiteSpace(CurrentSession)?state:null;
    }
    private static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var state=await AccountAsync(ct);if(state is null)return Unauthorized();
        var now=DateTime.UtcNow;
        var native=await db.AccountSessions.AsNoTracking().Where(s=>s.UserId==state.User.Id).ToListAsync(ct);
        var protocol=(await store.GetSessionsAsync(new SessionFilter {SubjectId=state.User.Id},ct))
            .Where(s=>!s.Expires.HasValue||s.Expires>now).ToArray();
        var active=protocol.Select(s=>s.SessionId).ToHashSet(StringComparer.Ordinal);
        var seen=await db.AccountSecurityEvents.AsNoTracking().Where(e=>e.UserId==state.User.Id&&e.SessionId!=null)
            .GroupBy(e=>e.SessionId!.Value).Select(g=>new {Id=g.Key,Time=g.Max(e=>e.OccurredOnUtc)}).ToDictionaryAsync(e=>e.Id,e=>e.Time,ct);
        var descriptions=await db.AccountSecurityEvents.AsNoTracking()
            .Where(e=>e.UserId==state.User.Id&&e.SessionId!=null&&e.Kind=="session_device_info")
            .OrderByDescending(e=>e.OccurredOnUtc).Take(500).ToListAsync(ct);
        var rows=new List<AccountDeviceSession>();
        foreach(var s in native.Where(s=>s.RevokedOnUtc==null&&s.ExpiresOnUtc>now&&s.SecurityStamp==state.User.SecurityStamp&&active.Contains(s.Id.ToString("D"))))
        {
            AccountDeviceMetadata metadata=null;
            var description=descriptions.FirstOrDefault(e=>e.SessionId==s.Id)?.Details;
            try{if(description is not null)metadata=JsonSerializer.Deserialize<AccountDeviceMetadata>(description);}catch(JsonException){}
            var name=metadata?.DeviceName??("登录设备 · "+s.Id.ToString("N")[^6..]);
            rows.Add(new(s.Id.ToString("D"),name,metadata?.Platform??"未提供",Utc(s.CreatedOnUtc),Utc(seen.GetValueOrDefault(s.Id,s.CreatedOnUtc)),Utc(s.ExpiresOnUtc),s.Id.ToString("D")==CurrentSession));
        }
        var nativeIds=native.Select(s=>s.Id.ToString("D")).ToHashSet(StringComparer.Ordinal);
        foreach(var s in protocol.Where(s=>!nativeIds.Contains(s.SessionId)))
            rows.Add(new(s.SessionId,"浏览器或其他客户端","未提供",Utc(s.Created),Utc(s.Renewed),s.Expires.HasValue?Utc(s.Expires.Value):null,s.SessionId==CurrentSession));
        return Ok(rows.OrderByDescending(s=>s.IsCurrent).ThenByDescending(s=>s.LastSeenAt).Take(100));
    }
    [HttpPut("current-device")]
    public async Task<IActionResult> Describe(AccountDeviceMetadata input,CancellationToken ct)
    {
        var state=await AccountAsync(ct);if(state is null)return Unauthorized();
        if(!Guid.TryParse(CurrentSession,out var id)||!await db.AccountSessions.AnyAsync(s=>s.Id==id&&s.UserId==state.User.Id,ct))return NoContent();
        var name=input.DeviceName?.Trim();var platform=input.Platform?.Trim();
        if(string.IsNullOrEmpty(name)||name.Length>80||string.IsNullOrEmpty(platform)||platform.Length>32||name.Any(char.IsControl)||platform.Any(char.IsControl))
            return BadRequest(new {detail="设备名称或系统信息无效。"});
        var json=JsonSerializer.Serialize(new AccountDeviceMetadata(name,platform));
        var previous=await db.AccountSecurityEvents.Where(e=>e.UserId==state.User.Id&&e.SessionId==id&&e.Kind=="session_device_info")
            .OrderByDescending(e=>e.OccurredOnUtc).Select(e=>e.Details).FirstOrDefaultAsync(ct);
        if(previous!=json)
        {
            db.AccountSecurityEvents.Add(new(){UserId=state.User.Id,ActorUserId=state.User.Id,SessionId=id,Kind="session_device_info",Allowed=true,Details=json});
            await db.SaveChangesAsync(ct);
        }
        return NoContent();
    }
    [HttpPost("revoke")]
    public async Task<IActionResult> Revoke(AccountRevokeDeviceRequest input,CancellationToken ct)
    {
        var state=await AccountAsync(ct);if(state is null)return Unauthorized();
        var id=input.SessionId;
        if(string.IsNullOrWhiteSpace(id)||id.Length>100||id.Any(char.IsControl))return BadRequest();
        if(Guid.TryParse(id,out var canonical))id=canonical.ToString("D");
        if(id==CurrentSession)return Conflict(new {detail="这是当前登录，请使用当前设备的退出登录。"});
        // The subject is always server-derived. A foreign or unknown session is indistinguishable.
        var native=Guid.TryParse(id,out var guid)&&await db.AccountSessions.AnyAsync(s=>s.Id==guid&&s.UserId==state.User.Id,ct);
        var protocol=(await store.GetSessionsAsync(new SessionFilter {SubjectId=state.User.Id,SessionId=id},ct)).Any();
        if(!native&&!protocol)return NotFound();
        await sessions.RevokeProtocolAsync(state.User.Id,id,"owner_remote_logout",ct);
        return NoContent();
    }
}
