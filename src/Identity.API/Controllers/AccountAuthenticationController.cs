namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/auth")]
public sealed class AccountAuthenticationController(UserManager<ApplicationUser> users,SignInManager<ApplicationUser> signIn,
    AccountSessionService sessions,AccessTokenValidator validator,AccountSessionAuthority authority,ApplicationDbContext db,
    ILogger<AccountAuthenticationController> logger) : ControllerBase
{
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login(AccountLoginRequest request,CancellationToken ct)
    {
        var user=await users.FindByNameAsync(request.UserName.Trim());
        if(user is null||user.PasswordResetRequired||user.LockoutEnd>DateTimeOffset.UtcNow||user.GuestExpiresAt.HasValue||!AccountPermissions.IsRegistered(await users.GetRolesAsync(user))
            ||!(await signIn.CheckPasswordSignInAsync(user,request.Password,lockoutOnFailure:true)).Succeeded)
        {
            db.AccountSecurityEvents.Add(new(){UserId=user?.Id,Kind="login_denied",Allowed=false,Details="invalid_credentials"});
            await db.SaveChangesAsync(ct);
            return Unauthorized(new{error="invalid_credentials",message="用户名或密码错误，或账号当前不可用。"});
        }
        user.MachineId=AccountSessionService.Machine(request.MachineId);
        user.LastActivityAt=DateTime.UtcNow;user.FirstActivedTime??=DateTime.UtcNow;
        var update=await users.UpdateAsync(user);
        if(!update.Succeeded)return Conflict(new{error="account_changed",message="账号状态发生变化，请重试。"});
        Response.Headers.CacheControl="no-store";
        return Ok(await sessions.CreateAsync(user,request.MachineId,ct));
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> Refresh(AccountRefreshRequest request,CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        var result=await sessions.RefreshAsync(request.RefreshToken,request.MachineId,ct);
        return result is null?BadRequest(new{error="invalid_grant",message="登录会话已失效，请重新登录。"}):Ok(result);
    }

    [HttpGet("context")]
    [AllowAnonymous]
    public async Task<IActionResult> Context(CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        var bearer=Request.Headers.Authorization.ToString();
        if(!bearer.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase))return Unauthorized();
        var principal=await validator.ValidateAsync(bearer[7..].Trim(),ct);
        var resource=Request.Headers["X-Authorization-Resource"].ToString();
        // This endpoint is anonymous and reachable through the gateway, so a caller whose
        // token does not verify must never be able to reach the database. Auditing before
        // this point let anyone grow the security event table with arbitrary requests.
        if(principal is null)
        {
            logger.LogInformation("身份核验拒绝了未通过签名校验的请求：{Resource}",resource);
            return Unauthorized();
        }
        var state=await authority.GetAsync(principal,ct);
        var scopeValues=principal.FindAll("scope").Select(x=>x.Value).ToArray();
        var required=Request.Headers["X-Authorization-Permission"].ToString();
        var permission=DatabaseAccountPermissions.KnownScopes.Contains(required)?required:null;
        var allowed=state is not null&&(permission is null||scopeValues.Contains(permission));
        // Decide first, audit second: the row records an outcome instead of participating
        // in it, and a failing write can no longer turn a valid session into a 401.
        await RecordAsync(state,scopeValues,permission,resource,allowed,ct);
        return state is null?Unauthorized():Ok(new{subject=state.User.Id,personGuid=state.PersonGuid,roles=state.Roles,
            scopes=scopeValues,active=true,sessionId=state.SessionId});
    }

    private async Task RecordAsync(AccountAuthorityState state,string[] scopeValues,string permission,string resource,bool allowed,CancellationToken ct)
    {
        var details=$"{resource}; roles={string.Join(',',state?.Roles??Array.Empty<string>())}; scopes={string.Join(',',scopeValues)}; required={permission}";
        try
        {
            db.AccountSecurityEvents.Add(new(){UserId=state?.User.Id,SessionId=state?.SessionId,PersonGuid=state?.PersonGuid,
                Kind=permission is null?"identity_checked":"scope_checked",Allowed=allowed,Details=details[..Math.Min(2000,details.Length)]});
            await db.SaveChangesAsync(ct);
        }
        catch(Exception ex)
        {
            logger.LogWarning(ex,"身份核验审计写入失败，已忽略。");
            db.ChangeTracker.Clear();
        }
    }

    [HttpGet("/api/identity/admin/security-events")]
    [Authorize(Policy="PlatformAdmin")]
    public async Task<IActionResult> SecurityEvents([FromQuery]string userId,[FromQuery]Guid? sessionId,[FromQuery]int take=50,CancellationToken ct=default)
    {
        Response.Headers.CacheControl="no-store";
        var rows=db.AccountSecurityEvents.AsNoTracking();
        if(!string.IsNullOrWhiteSpace(userId))rows=rows.Where(x=>x.UserId==userId);
        if(sessionId.HasValue)rows=rows.Where(x=>x.SessionId==sessionId);
        return Ok(await rows.OrderByDescending(x=>x.OccurredOnUtc).Take(Math.Clamp(take,1,100)).ToListAsync(ct));
    }
}

public sealed record AccountLoginRequest([Required,MaxLength(256)]string UserName,[Required,MaxLength(1024)]string Password,[MaxLength(200)]string MachineId);
public sealed record AccountRefreshRequest([Required,MaxLength(256)]string RefreshToken,[MaxLength(200)]string MachineId);
