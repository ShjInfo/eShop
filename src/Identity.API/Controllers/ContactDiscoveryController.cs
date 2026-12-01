using System.Security.Cryptography;
using System.Text.Json;
using eShop.Chat;
using eShop.Identity.API.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/contact-discovery")]
[Authorize(AuthenticationSchemes="Bearer")]
[EnableRateLimiting("ContactDiscovery")]
[RequestSizeLimit(131072)]
public sealed class ContactDiscoveryController(ApplicationDbContext db,UserManager<ApplicationUser> users,
    ContactDiscoveryRuntime runtime,ContactDiscoverySessions sessions,IDataProtectionProvider protection):ControllerBase
{
    private string Actor=>User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value??"";
    private sealed record Ticket(string Actor,string Target,Guid Person,string Name,string Phone,string Stamp,Guid? Visibility,DateTime Expires);
    private IDataProtector Protector=>protection.CreateProtector("jsh-contact-discovery-candidate-v1");
    private async Task<ApplicationUser> RequireActor(CancellationToken ct,bool enabled=false)
    {
        var user=await db.Users.AsNoTracking().SingleOrDefaultAsync(u=>u.Id==Actor,ct);
        if(user is null)throw new PasswordResetException(401,"请先登录。");
        if(!await Eligible(user))throw new PasswordResetException(403,"当前账号不能使用联系人发现。");
        if(enabled&&(!user.DiscoverContacts||user.ContactDiscoveryConsentVersion!=1))throw new PasswordResetException(409,"请先主动开启发现通讯录好友。");
        return user;
    }
    private async Task<bool> Eligible(ApplicationUser user)=>!(user.LockoutEnd>DateTimeOffset.UtcNow)&&!user.PasswordResetRequired
        &&!user.GuestExpiresAt.HasValue&&await users.IsInRoleAsync(user,"Registered")&&!await users.IsInRoleAsync(user,"Guests");
    private ContactDiscoverySettings State(ApplicationUser u)=>new(u.DiscoverContacts,u.AllowPhoneDiscovery,
        u.PhoneNumberConfirmed&&!string.IsNullOrWhiteSpace(u.PhoneNumber),runtime.Ready,u.ContactDiscoveryConsentVersion);
    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        Response.Headers.CacheControl="no-store";
        try{return Ok(await action());}
        catch(PasswordResetException ex){return StatusCode(ex.Status,new{detail=ex.Message});}
        catch(Exception ex)when(ex is JsonException or FormatException or CryptographicException){return BadRequest(new{detail="匹配信息无效，请重新发起。"});}
    }
    [HttpGet("settings")]
    public Task<IActionResult> Settings(CancellationToken ct)=>Run(async()=>State(await RequireActor(ct)));

    [HttpPost("settings")]
    public Task<IActionResult> Save(ContactDiscoverySettingsInput input,CancellationToken ct)=>Run(async()=>{
        if(input.ConsentVersion!=1)throw new PasswordResetException(409,"发现规则已更新，请重新核对授权。");
        await RequireActor(ct);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>{
            db.ChangeTracker.Clear();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var user=await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\"={Actor} FOR UPDATE").SingleAsync(ct);
            if(input.AllowPhoneDiscovery&&(!user.PhoneNumberConfirmed||string.IsNullOrWhiteSpace(user.PhoneNumber)))
                throw new PasswordResetException(409,"请先在账号安全中验证本人手机号，再允许通过手机号找到我。");
            if(user.AllowPhoneDiscovery!=input.AllowPhoneDiscovery)user.ContactDiscoveryVisibilityVersion=Guid.NewGuid();
            if(user.DiscoverContacts!=input.DiscoverContacts||user.AllowPhoneDiscovery!=input.AllowPhoneDiscovery||user.ContactDiscoveryConsentVersion!=1)
                db.AccountSecurityEvents.Add(new(){UserId=Actor,Kind="contact_discovery_consent_changed",Allowed=true,
                    Details=$"rules=1;discover={input.DiscoverContacts};findable={input.AllowPhoneDiscovery}"});
            user.DiscoverContacts=input.DiscoverContacts;user.AllowPhoneDiscovery=input.AllowPhoneDiscovery;user.ContactDiscoveryConsentVersion=1;
            user.ConcurrencyStamp=Guid.NewGuid().ToString("D");
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            if(!input.DiscoverContacts)sessions.Clear(Actor);
            if(!input.AllowPhoneDiscovery)sessions.ClearTarget(Actor);
            return (object)State(user);
        });
    });
    [HttpPost("start")]
    public Task<IActionResult> Start(ContactDiscoveryStartInput input,CancellationToken ct)=>Run(async()=>{
        if(input.Count is <1 or >256)throw new PasswordResetException(400,"每次请选择 1 至 256 个有效号码。");
        await RequireActor(ct,true);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>{
            db.ChangeTracker.Clear();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var user=await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\"={Actor} FOR UPDATE").SingleAsync(ct);
            if(!user.DiscoverContacts)throw new PasswordResetException(409,"发现已关闭。");
            var now=DateTime.UtcNow;
            var day=DateTime.SpecifyKind(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date,DateTimeKind.Utc);
            if(user.ContactDiscoveryLastRun>now.AddMinutes(-1))throw new PasswordResetException(429,"请稍候一分钟再匹配。");
            if(user.ContactDiscoveryBudgetDate!=day){user.ContactDiscoveryBudgetDate=day;user.ContactDiscoveryBudgetCount=0;}
            if(user.ContactDiscoveryBudgetCount+input.Count>1024)throw new PasswordResetException(429,"今日发现额度已用完，请明天再试。");
            user.ContactDiscoveryBudgetCount+=input.Count;user.ContactDiscoveryLastRun=now;
            user.ConcurrencyStamp=Guid.NewGuid().ToString("D");
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        });
        var registered=from membership in db.UserRoles join role in db.Roles on membership.RoleId equals role.Id where role.NormalizedName=="REGISTERED" select membership.UserId;
        var guests=from membership in db.UserRoles join role in db.Roles on membership.RoleId equals role.Id where role.NormalizedName=="GUESTS" select membership.UserId;
        var rows=await (from u in db.Users.AsNoTracking()
            join b in db.AccountPersonBindings on u.Id equals b.UserId
            where u.PhoneNumberConfirmed&&u.PhoneNumber!=null&&u.PhoneNumber!=""&&registered.Contains(u.Id)&&!guests.Contains(u.Id)
                &&!u.GuestExpiresAt.HasValue&&!u.PasswordResetRequired&&(u.LockoutEnd==null||u.LockoutEnd<=DateTimeOffset.UtcNow)
            orderby u.Id select new {u.Id,b.PersonGuid,u.UserName,u.Name,u.PhoneNumber,u.AllowPhoneDiscovery,u.ContactDiscoveryConsentVersion}).Take(50001).ToArrayAsync(ct);
        if(rows.Length>50000)throw new PasswordResetException(503,"发现目录正在扩容，请稍后再试。");
        using var setup=await runtime.RunAsync(new{action="setup",count=input.Count,rows=rows.Select(u=>new{phone=u.PhoneNumber,allowed=u.Id!=Actor&&u.AllowPhoneDiscovery&&u.ContactDiscoveryConsentVersion==1})},ct);
        var targets=new Dictionary<string,ContactDiscoverySessions.Target>();
        foreach(var entry in setup.RootElement.GetProperty("entries").EnumerateArray()){
            var row=rows[entry.GetProperty("index").GetInt32()];
            targets.Add(entry.GetProperty("lookup").GetString()!,new(row.Id,row.PersonGuid,row.UserName??row.Name??"平台客户",row.PhoneNumber));
        }
        var state=new ContactDiscoverySessions.Session(Actor,input.Count,Convert.FromBase64String(setup.RootElement.GetProperty("key").GetString()!),targets);
        // One live batch per account. Previously issued candidate tickets remain independently rechecked.
        sessions.Clear(Actor);var id=sessions.Add(state);
        return new ContactDiscoveryStart(id,setup.RootElement.GetProperty("setup").GetString()!,state.Expires);
    });
    [HttpPost("evaluate")]
    public Task<IActionResult> Evaluate(ContactDiscoveryEvaluate input,CancellationToken ct)=>Run(async()=>{
        await RequireActor(ct,true);if(input.Request is null||input.Request.Length>65536)throw new PasswordResetException(400,"匹配数据过大。");
        var state=sessions.Require(input.Session,Actor);await state.Gate.WaitAsync(ct);
        try{
            if(state.Evaluated)throw new PasswordResetException(409,"本批匹配已处理，请重新发起。");
            state.Evaluated=true;
            using var reply=await runtime.RunAsync(new{action="evaluate",count=state.Count,key=Convert.ToBase64String(state.Key),request=input.Request},ct);
            return new ContactDiscoveryEvaluation(reply.RootElement.GetProperty("response").GetString()!);
        }finally{CryptographicOperations.ZeroMemory(state.Key);state.Gate.Release();}
    });
    [HttpPost("candidates")]
    public Task<IActionResult> Candidates(ContactDiscoveryResolve input,CancellationToken ct)=>Run(async()=>{
        await RequireActor(ct,true);var state=sessions.Require(input.Session,Actor);await state.Gate.WaitAsync(ct);
        try{
            if(!state.Evaluated||state.Resolved||input.Lookups is null||input.Lookups.Length>state.Count||input.Lookups.Any(l=>l is null||!Regex.IsMatch(l,"^[a-f0-9]{64}$")))
                throw new PasswordResetException(400,"匹配结果无效或已读取。");
            state.Resolved=true;var results=new List<ContactDiscoveryCandidate>();
            foreach(var lookup in input.Lookups.Distinct()){
                if(!state.Targets.TryGetValue(lookup,out var target))continue;
                var user=await db.Users.SingleOrDefaultAsync(u=>u.Id==target.Subject,ct);
                if(user is null||!user.AllowPhoneDiscovery||!user.PhoneNumberConfirmed||user.PhoneNumber!=target.Phone||!await Eligible(user))continue;
                var ticket=new Ticket(Actor,target.Subject,target.Person,target.Name,user.PhoneNumber,user.SecurityStamp??"",user.ContactDiscoveryVisibilityVersion,DateTime.UtcNow.AddMinutes(5));
                results.Add(new(lookup,target.Name,Protector.Protect(JsonSerializer.Serialize(ticket))));
            }
            return results.ToArray();
        }finally{state.Gate.Release();}
    });
    [HttpPost("validate")]
    public Task<IActionResult> Validate(ContactDiscoveryTicket input,CancellationToken ct)=>Run(async()=>{
        await RequireActor(ct,true);
        if(input.Ticket is null||input.Ticket.Length>4096)throw new PasswordResetException(400,"发现名片无效。");
        var ticket=JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(input.Ticket));
        if(ticket is null||ticket.Actor!=Actor||ticket.Expires<=DateTime.UtcNow||ticket.Target==Actor)throw new PasswordResetException(409,"发现名片已失效，请重新匹配。");
        var user=await db.Users.SingleOrDefaultAsync(u=>u.Id==ticket.Target,ct);
        var bound=await db.AccountPersonBindings.AnyAsync(b=>b.UserId==ticket.Target&&b.PersonGuid==ticket.Person,ct);
        if(user is null||!bound||!user.AllowPhoneDiscovery||!user.PhoneNumberConfirmed||user.PhoneNumber!=ticket.Phone
            ||user.ContactDiscoveryVisibilityVersion!=ticket.Visibility||(user.SecurityStamp??"")!=ticket.Stamp||!await Eligible(user))
            throw new PasswordResetException(409,"对方发现名片已失效，请重新匹配。");
        return new ContactDiscoveryRecipient(user.Id,ticket.Person,user.UserName??user.Name??"平台客户");
    });
}
