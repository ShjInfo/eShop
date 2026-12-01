namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/accounts")]
[Authorize(Policy="PlatformAdmin")]
public sealed class AccountStatusController(ApplicationDbContext db,UserManager<ApplicationUser> users,PersistentAccountSessions sessions,
    ILogger<AccountStatusController> logger,IConfiguration configuration):ControllerBase
{
    [HttpPut("{personGuid:guid}/status")]
    public async Task<IActionResult> SetStatus(Guid personGuid,AccountStatusRequest request,CancellationToken ct)
    {
        var subject=await db.AccountPersonBindings.AsNoTracking().Where(binding=>binding.PersonGuid==personGuid)
            .Select(binding=>binding.UserId).SingleOrDefaultAsync(ct);
        return subject is null?NotFound(new{detail="客户账号不存在。"}):await ChangeStatusAsync(subject,request,ct);
    }

    [HttpPut("by-subject/{userId}/status")]
    public Task<IActionResult> SetStatusBySubject(string userId,AccountStatusRequest request,CancellationToken ct)
    {
        if(request.ExpectedActive is null||request.OperationId is null||request.OperationId==Guid.Empty)
            return Task.FromResult<IActionResult>(BadRequest(new{detail="缺少当前状态或操作编号，请刷新客户列表。"}));
        return ChangeStatusAsync(userId,request,ct);
    }

    [HttpPut("/api/identity/internal/community-account-execution")]
    [AllowAnonymous]
    public async Task<IActionResult> ExecuteCommunityDecision(eShop.ServiceDefaults.CommunityAccountExecution request,CancellationToken ct)
    {
        if(!Request.Headers.TryGetValue("X-Community-Execution",out var signature)||signature.Count!=1||
            !request.Verify(configuration,signature.ToString(),DateTimeOffset.UtcNow))return Unauthorized();
        var actor=await db.AccountPersonBindings.AsNoTracking().Where(x=>x.PersonGuid==request.Actor).Select(x=>x.UserId).SingleOrDefaultAsync(ct);
        var target=await db.AccountPersonBindings.AsNoTracking().Where(x=>x.PersonGuid==request.Person).Select(x=>x.UserId).SingleOrDefaultAsync(ct);
        if(actor is null||target is null)return NotFound(new{detail="团长或目标客户尚未关联身份账号。"});
        return await ChangeStatusAsync(target,new(request.Active,request.Reason,null,request.DecisionId),ct,actor);
    }

    private async Task<IActionResult> ChangeStatusAsync(string userId,AccountStatusRequest request,CancellationToken ct,string delegatedActor=null)
    {
        Response.Headers.CacheControl="no-store";
        var reason=request.Reason?.Trim();
        if(request.OperationId==Guid.Empty)return BadRequest(new{detail="操作编号无效，请刷新客户列表。"});
        if(string.IsNullOrWhiteSpace(reason)||reason.Length>2000)
            return BadRequest(new{detail="必须填写状态变更理由（1 至 2000 字）。"});
        var actorId=delegatedActor??User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var actor=string.IsNullOrWhiteSpace(actorId)?null:await users.FindByIdAsync(actorId);
        if(actor is null||actor.LockoutEnd>DateTimeOffset.UtcNow||(delegatedActor is null&&!await users.IsInRoleAsync(actor,SystemAdministrator.Role))
            ||!await users.IsInRoleAsync(actor,"Registered")||await users.IsInRoleAsync(actor,"Guests"))return Forbid();
        var operationId=request.OperationId??Guid.NewGuid();
        var attempted=false;
        var disabled=false;
        IActionResult result;
        try {result=await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            if(attempted)db.ChangeTracker.Clear();attempted=true;
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var user=await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\"={userId} FOR UPDATE").SingleOrDefaultAsync(ct);
            if(user is null)return (IActionResult)NotFound(new{detail="客户账号不存在。"});
            var currentActive=user.LockoutEnd is null||user.LockoutEnd<=DateTimeOffset.UtcNow;
            var saved=await db.ActivityLogs.AsNoTracking().SingleOrDefaultAsync(log=>log.OperationId==operationId,ct);
            if(saved is not null)
            {
                if(saved.UserId!=userId||saved.PersonId!=actorId||saved.NewActive!=request.Active||saved.Reason!=reason)
                    return Conflict(new{detail="该操作编号已使用，请刷新客户列表后重试。"});
                disabled=!currentActive;
                return Ok(Status(user,saved.Id,"该操作已记录，当前状态已同步。"));
            }
            if(string.Equals(user.UserName,SystemAdministrator.UserName,StringComparison.OrdinalIgnoreCase))
                return BadRequest(new{detail="系统管理员状态不能修改。"});
            if(user.Id==actorId&&!request.Active)return BadRequest(new{detail="不能停用当前登录账号。"});
            if(!await users.IsInRoleAsync(user,"Registered")||await users.IsInRoleAsync(user,"Guests"))
                return BadRequest(new{detail="仅可修改已注册客户的状态。"});
            if(request.ExpectedActive.HasValue&&request.ExpectedActive!=currentActive)
                return Conflict(new{detail="客户状态已被修改，请刷新列表后重新提交。"});
            if(currentActive==request.Active)return Ok(Status(user,null,"客户状态未变化。"));
            var logType=await db.ActivityLogTypes.SingleOrDefaultAsync(type=>type.SystemKeyword==ActivityLogType.CustomerStatusKeyword&&type.Enabled,ct);
            if(logType is null)return StatusCode(503,new{detail="客户状态日志类型未启用，状态未修改。"});
            var personGuid=await db.AccountPersonBindings.Where(binding=>binding.UserId==userId)
                .Select(binding=>(Guid?)binding.PersonGuid).SingleOrDefaultAsync(ct);
            user.LockoutEnabled=true;user.LockoutEnd=request.Active?null:DateTimeOffset.MaxValue;
            var updated=await users.UpdateAsync(user);
            if(!updated.Succeeded)return Conflict(new{detail="账号状态发生变化，请重试。"});
            if(!request.Active)
            {
                if(!(await users.UpdateSecurityStampAsync(user)).Succeeded)return Conflict(new{detail="无法撤销旧会话，请重试。"});
                await db.AccountSessions.Where(x=>x.UserId==user.Id&&!x.RevokedOnUtc.HasValue)
                    .ExecuteUpdateAsync(update=>update.SetProperty(x=>x.RevokedOnUtc,DateTime.UtcNow),ct);
            }
            var log=new ActivityLog{OperationId=operationId,ActivityLogTypeId=logType.Id,PersonId=actorId,
                UserId=user.Id,UserName=user.UserName??user.Id,PersonGuid=personGuid,
                ActorName=actor.UserName??actorId,OldActive=currentActive,NewActive=request.Active,Reason=reason,
                Comment=$"客户“{user.UserName}”由{(currentActive?"启用":"停用")}改为{(request.Active?"启用":"停用")}。理由：{reason}",CreatedOnUtc=DateTime.UtcNow};
            db.ActivityLogs.Add(log);
            db.AccountSecurityEvents.Add(new(){UserId=user.Id,PersonGuid=personGuid,
                ActorUserId=actorId,Kind=request.Active?"account_enabled":"account_disabled",Allowed=true,Details=reason});
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);disabled=!request.Active;
            return Ok(Status(user,log.Id,"客户状态已保存。"));
        });}
        catch(DbUpdateException ex) when(ex.InnerException is Npgsql.PostgresException{SqlState:"23505"})
        {return Conflict(new{detail="该操作正在处理中，请刷新客户列表核实结果。"});}
        if(result is OkObjectResult&&disabled)
        {
            // Account lockout, security stamp and native-session revocation already committed
            // with ActivityLog. Protocol cleanup cannot turn a logged change into an uncertain failure.
            try {await sessions.RevokeAsync(userId,null,"account_disabled",ct);}
            catch(Exception ex){logger.LogWarning(ex,"Disabled account {UserId} protocol-session cleanup failed; access remains revoked",userId);}
        }
        return result;
    }

    private static AccountStatusResult Status(ApplicationUser user,int? logId,string message)=>new(user.Id,
        user.LockoutEnd is null||user.LockoutEnd<=DateTimeOffset.UtcNow,user.LockoutEnabled,user.LockoutEnd,user.AccessFailedCount,logId,message);
}

public sealed record AccountStatusRequest(bool Active,string Reason=null,bool? ExpectedActive=null,Guid? OperationId=null);
public sealed record AccountStatusResult(string UserId,bool Active,bool LockoutEnabled,DateTimeOffset? LockoutEnd,int AccessFailedCount,int? ActivityLogId,string Message);
