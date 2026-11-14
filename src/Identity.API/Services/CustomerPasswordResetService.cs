using System.Security.Cryptography;
using System.Text;

namespace eShop.Identity.API.Services;

public sealed class CustomerPasswordResetService(ApplicationDbContext db,UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,PersistentAccountSessions sessions,ILogger<CustomerPasswordResetService> logger)
{
    private static string Hash(string code)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant())));

    public async Task<CustomerPasswordResetResult> IssueAsync(string actorId,string userId,string adminPassword,string reason,CancellationToken ct)
    {
        var actor=await users.FindByIdAsync(actorId);
        if(actor is null||actor.PasswordResetRequired||!AccountPermissions.IsPlatformAdministrator((await users.GetRolesAsync(actor)).ToArray()))
            throw new PasswordResetException(403,"当前账号无权复位客户密码。");
        if(!(await signIn.CheckPasswordSignInAsync(actor,adminPassword,true)).Succeeded)
            throw new PasswordResetException(400,"管理员密码验证失败，或账号已临时锁定。");
        reason=reason?.Trim();
        if(string.IsNullOrWhiteSpace(reason)||reason.Length>2000)throw new PasswordResetException(400,"请填写复位原因（1 至 2000 字）。");
        var result=await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            db.ChangeTracker.Clear();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var user=await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\"={userId} FOR UPDATE").SingleOrDefaultAsync(ct);
            if(user is null)throw new PasswordResetException(404,"客户不存在。");
            var roles=await users.GetRolesAsync(user);
            if(user.Id==actorId||string.Equals(user.UserName,SystemAdministrator.UserName,StringComparison.OrdinalIgnoreCase)
                ||roles.Contains(SystemAdministrator.Role)||!AccountPermissions.IsRegistered(roles.ToArray()))
                throw new PasswordResetException(400,"仅支持复位普通注册客户；管理员请使用自己的修改密码流程。");
            if(user.LockoutEnd==DateTimeOffset.MaxValue)throw new PasswordResetException(400,"客户已停用，请先按流程核实账号状态。");
            var previous=await db.CustomerPasswordResets.SingleOrDefaultAsync(x=>x.UserId==user.Id,ct);
            if(previous is not null&&previous.CreatedOnUtc>DateTime.UtcNow.AddMinutes(-1))
                throw new PasswordResetException(429,"操作过于频繁，请一分钟后再试。");
            var logType=await db.ActivityLogTypes.SingleOrDefaultAsync(x=>x.SystemKeyword==ActivityLogType.CustomerPasswordResetKeyword&&x.Enabled,ct);
            if(logType is null)throw new PasswordResetException(503,"客户密码复位日志类型未启用，密码未复位。");
            var personGuid=await db.AccountPersonBindings.Where(x=>x.UserId==user.Id).Select(x=>(Guid?)x.PersonGuid).SingleOrDefaultAsync(ct);
            var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var reset=previous??new CustomerPasswordReset{UserId=user.Id};
            reset.CodeHash=Hash(code);reset.CreatedOnUtc=DateTime.UtcNow;reset.ExpiresOnUtc=DateTime.UtcNow.AddMinutes(30);
            reset.ConsumedOnUtc=null;reset.FailedAttempts=0;
            if(previous is null)db.CustomerPasswordResets.Add(reset);
            user.PasswordResetRequired=true;
            if(!(await users.UpdateSecurityStampAsync(user)).Succeeded)throw new PasswordResetException(409,"账号状态已变化，请刷新后重试。");
            await db.AccountSessions.Where(x=>x.UserId==user.Id&&x.RevokedOnUtc==null)
                .ExecuteUpdateAsync(update=>update.SetProperty(x=>x.RevokedOnUtc,DateTime.UtcNow),ct);
            db.ActivityLogs.Add(new(){OperationId=Guid.NewGuid(),ActivityLogTypeId=logType.Id,PersonId=actorId,
                ActorName=actor.UserName??actorId,UserId=user.Id,UserName=user.UserName??user.Id,PersonGuid=personGuid,
                Reason=reason,Comment=$"为客户“{user.UserName}”手工复位密码。原因：{reason}",CreatedOnUtc=reset.CreatedOnUtc});
            db.AccountSecurityEvents.Add(new(){UserId=user.Id,PersonGuid=personGuid,ActorUserId=actorId,Kind="password_reset_issued",Allowed=true,Details=reason});
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return new CustomerPasswordResetResult(user.Id,code,reset.ExpiresOnUtc,"复位码仅显示本次，有效期 30 分钟。请核实客户身份后交付；客户须先设置新密码再登录。");
        });
        try{await sessions.RevokeAsync(userId,null,"administrator_password_reset",ct);}
        catch(Exception ex){logger.LogWarning(ex,"客户 {UserId} 密码复位后的协议会话清理失败；账号和旧令牌已禁止访问。",userId);}
        return result;
    }

    public Task<bool> CompleteAsync(string userName,string code,string newPassword,CancellationToken ct)
        =>db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            db.ChangeTracker.Clear();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var normalized=users.NormalizeName(userName.Trim());
            var user=await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"NormalizedUserName\"={normalized} FOR UPDATE").SingleOrDefaultAsync(ct);
            if(user is null||!user.PasswordResetRequired||user.LockoutEnd==DateTimeOffset.MaxValue)return false;
            var roles=(await users.GetRolesAsync(user)).ToArray();
            if(!AccountPermissions.IsRegistered(roles)||roles.Contains(SystemAdministrator.Role)
                ||string.Equals(user.UserName,SystemAdministrator.UserName,StringComparison.OrdinalIgnoreCase))return false;
            var reset=await db.CustomerPasswordResets.SingleOrDefaultAsync(x=>x.UserId==user.Id,ct);
            if(reset is null||reset.ConsumedOnUtc.HasValue||reset.ExpiresOnUtc<=DateTime.UtcNow||reset.FailedAttempts>=5)return false;
            if(!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(reset.CodeHash),Convert.FromHexString(Hash(code))))
            {
                reset.FailedAttempts++;
                db.AccountSecurityEvents.Add(new(){UserId=user.Id,Kind="password_reset_denied",Allowed=false,Details="invalid_code"});
                await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return false;
            }
            if(await users.CheckPasswordAsync(user,newPassword))throw new PasswordResetException(400,"新密码不能与原密码相同。");
            var token=await users.GeneratePasswordResetTokenAsync(user);
            var changed=await users.ResetPasswordAsync(user,token,newPassword);
            if(!changed.Succeeded)throw new PasswordResetException(400,"新密码不符合要求："+string.Join("；",changed.Errors.Select(x=>x.Description)));
            user.PasswordResetRequired=false;user.LockoutEnd=null;user.AccessFailedCount=0;
            if(!(await users.UpdateAsync(user)).Succeeded)throw new PasswordResetException(409,"账号状态已变化，请重试。");
            reset.ConsumedOnUtc=DateTime.UtcNow;
            db.AccountSecurityEvents.Add(new(){UserId=user.Id,Kind="password_reset_completed",Allowed=true});
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return true;
        });
}

public sealed record CustomerPasswordResetResult(string UserId,string ResetCode,DateTime ExpiresOnUtc,string Message);
public sealed class PasswordResetException(int status,string message):Exception(message)
{ public int Status {get;}=status; }
