using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace eShop.Identity.API.Services;

public sealed class ContactVerificationService(ApplicationDbContext db,UserManager<ApplicationUser> users,
    IContactCodeDelivery delivery,ContactCodeDeliveryQueue queue,PersistentAccountSessions sessions,ILogger<ContactVerificationService> logger)
{
    private readonly PasswordHasher<ContactCodeChallenge> _hasher=new();
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Normalize(string channel,string destination)
    {
        destination=destination?.Trim()??"";
        if(channel=="email"&&destination.Length<=254&&MailAddress.TryCreate(destination,out var address)
            &&string.Equals(address.Address,destination,StringComparison.OrdinalIgnoreCase))return destination.ToUpperInvariant();
        if(channel=="sms")
        {
            destination=Regex.Replace(destination,@"[\s()\-]","");
            if(Regex.IsMatch(destination,@"^1[3-9][0-9]{9}$"))destination="+86"+destination;
            if(Regex.IsMatch(destination,@"^\+[1-9][0-9]{7,14}$"))return destination;
        }
        throw new PasswordResetException(400,"请输入有效邮箱或国际格式手机号（中国大陆手机号可直接填写 11 位）。");
    }

    public Task<ContactCodeResult> RequestRegistrationAsync(string channel,string destination,CancellationToken ct)
        =>IssueAsync("registration",channel,Normalize(channel,destination),null,ct);

    public async Task<ContactCodeResult> RequestBindingAsync(string userId,string channel,CancellationToken ct)
    {
        var user=await users.FindByIdAsync(userId);
        if(user is null||!AccountPermissions.IsRegistered((await users.GetRolesAsync(user)).ToArray()))throw new PasswordResetException(403,"请使用注册账号验证联系方式。");
        return await IssueAsync("binding",channel,Normalize(channel,channel=="email"?user.Email:user.PhoneNumber),user,ct);
    }

    public async Task<ContactCodeResult> RequestRecoveryAsync(string channel,string destination,CancellationToken ct)
    {
        var normalized=Normalize(channel,destination);
        EnsureDelivery(channel);
        var candidates=channel=="email"
            ?await db.Users.Where(u=>u.EmailConfirmed&&u.NormalizedEmail==normalized).Take(2).ToListAsync(ct)
            :await db.Users.Where(u=>u.PhoneNumberConfirmed&&(u.PhoneNumber==normalized
                ||normalized.StartsWith("+86")&&u.PhoneNumber==normalized.Substring(3))).Take(2).ToListAsync(ct);
        if(candidates.Count!=1||!await EligibleAsync(candidates[0]))return GenericResult(Guid.NewGuid());
        try{return await IssueAsync("recovery",channel,normalized,candidates[0],ct);}
        catch(PasswordResetException ex)when(ex.Status==429){return GenericResult(Guid.NewGuid());}
    }

    private void EnsureDelivery(string channel)
    {if(!delivery.IsConfigured(channel))throw new PasswordResetException(503,"所选验证码发送服务尚未配置，请联系管理员或选择其他方式。");}
    private static ContactCodeResult GenericResult(Guid id)=>new(id,"如果该联系方式已验证并关联有效客户，验证码将发送至该联系方式。请检查收件箱或短信。",600);
    private async Task<bool> EligibleAsync(ApplicationUser user)=>user.LockoutEnd!=DateTimeOffset.MaxValue
        &&!string.Equals(user.UserName,SystemAdministrator.UserName,StringComparison.OrdinalIgnoreCase)
        &&AccountPermissions.IsRegistered((await users.GetRolesAsync(user)).ToArray())&&!await users.IsInRoleAsync(user,SystemAdministrator.Role);

    private async Task<ContactCodeResult> IssueAsync(string purpose,string channel,string destination,ApplicationUser user,CancellationToken ct)
    {
        EnsureDelivery(channel);
        var code=RandomNumberGenerator.GetInt32(100_000_000).ToString("D8");
        var challenge=await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            db.ChangeTracker.Clear();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"contact:"+channel+":"+destination},0))",ct);
            var recent=db.ContactCodeChallenges.Where(c=>c.Channel==channel&&c.Destination==destination&&c.CreatedOnUtc>DateTime.UtcNow.AddHours(-1));
            if(await recent.CountAsync(ct)>=5||await recent.AnyAsync(c=>c.CreatedOnUtc>DateTime.UtcNow.AddMinutes(-1),ct))
                throw new PasswordResetException(429,"验证码发送过于频繁，请稍后再试。");
            var row=new ContactCodeChallenge{Id=Guid.NewGuid(),UserId=user?.Id,SecurityStamp=user?.SecurityStamp,
                Purpose=purpose,Channel=channel,Destination=destination,CreatedOnUtc=DateTime.UtcNow,ExpiresOnUtc=DateTime.UtcNow.AddMinutes(10)};
            row.CodeHash=_hasher.HashPassword(row,code);
            db.ContactCodeChallenges.Add(row);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return row;
        });
        if(!queue.TryWrite(new(challenge.Id,purpose,channel,destination,code,challenge.CreatedOnUtc,challenge.ExpiresOnUtc))&&purpose!="recovery")
            throw new PasswordResetException(503,"验证码发送繁忙，请稍后重新获取。");
        return purpose=="recovery"?GenericResult(challenge.Id):new(challenge.Id,"验证码发送请求已受理，请查看短信或邮件，10 分钟内有效。",600);
    }

    public Task<ContactVerificationResult> VerifyAsync(Guid id,string code,string currentUserId,CancellationToken ct)
        =>db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            db.ChangeTracker.Clear();
            var binding=await db.ContactCodeChallenges.AsNoTracking().Where(c=>c.Id==id&&c.Purpose=="binding").Select(c=>c.UserId).SingleOrDefaultAsync(ct);
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            if(binding is not null)
            {
                if(binding!=currentUserId)return null;
                await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\"={binding} FOR UPDATE").SingleOrDefaultAsync(ct);
            }
            var row=await db.ContactCodeChallenges.FromSqlInterpolated($"SELECT * FROM \"ContactCodeChallenges\" WHERE \"Id\"={id} FOR UPDATE").SingleOrDefaultAsync(ct);
            if(row is null||row.Purpose=="recovery")return null;
            if(!ValidateCode(row,code)){await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return null;}
            if(row.Purpose=="binding")
            {
                if(row.UserId!=currentUserId)return null;
                var user=await users.FindByIdAsync(currentUserId);
                if(user is null||user.SecurityStamp!=row.SecurityStamp||!Matches(user,row,false))return null;
                await EnsureUniqueAsync(row.Channel,row.Destination,user.Id,ct);
                if(row.Channel=="email")user.EmailConfirmed=true;
                else{user.PhoneNumber=row.Destination;user.PhoneNumberConfirmed=true;}
                if(!(await users.UpdateAsync(user)).Succeeded)throw new PasswordResetException(409,"账号状态已变化，请重新验证。");
                row.ConsumedOnUtc=DateTime.UtcNow;
                db.AccountSecurityEvents.Add(new(){UserId=user.Id,Kind="contact_verified",Allowed=true,Details=row.Channel});
            }
            var proof=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            row.VerifiedOnUtc=DateTime.UtcNow;row.VerificationTokenHash=Hash(proof);
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return new ContactVerificationResult(proof,"联系方式验证成功。");
        });

    private bool ValidateCode(ContactCodeChallenge row,string code)
    {
        if(!row.Delivered||row.ConsumedOnUtc.HasValue||row.VerifiedOnUtc.HasValue||row.ExpiresOnUtc<=DateTime.UtcNow||row.FailedAttempts>=5)return false;
        if(_hasher.VerifyHashedPassword(row,row.CodeHash,code.Trim())!=PasswordVerificationResult.Failed)return true;
        row.FailedAttempts++;
        db.AccountSecurityEvents.Add(new(){UserId=row.UserId,Kind="contact_code_denied",Allowed=false,Details=row.Purpose+":"+row.Channel});
        return false;
    }

    public async Task ConsumeRegistrationAsync(string channel,string destination,string proof,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(destination))return;
        var normalized=Normalize(channel,destination);
        var hash=Hash(proof??"");
        var row=await db.ContactCodeChallenges.FromSqlInterpolated($"SELECT * FROM \"ContactCodeChallenges\" WHERE \"VerificationTokenHash\"={hash} FOR UPDATE").SingleOrDefaultAsync(ct);
        if(row is null||row.Purpose!="registration"||row.Channel!=channel||row.Destination!=normalized||!row.VerifiedOnUtc.HasValue
            ||row.ConsumedOnUtc.HasValue||row.ExpiresOnUtc<=DateTime.UtcNow)throw new PasswordResetException(400,"请先验证注册时填写的邮箱或手机号。");
        await EnsureUniqueAsync(channel,normalized,null,ct);row.ConsumedOnUtc=DateTime.UtcNow;
    }

    private async Task EnsureUniqueAsync(string channel,string destination,string userId,CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"contact:"+channel+":"+destination},0))",ct);
        var exists=channel=="email"
            ?await db.Users.AnyAsync(u=>u.Id!=userId&&u.EmailConfirmed&&u.NormalizedEmail==destination,ct)
            :await db.Users.AnyAsync(u=>u.Id!=userId&&u.PhoneNumberConfirmed&&(u.PhoneNumber==destination
                ||destination.StartsWith("+86")&&u.PhoneNumber==destination.Substring(3)),ct);
        if(exists)throw new PasswordResetException(409,"该联系方式已绑定其他账号，请使用其他联系方式或联系管理员。");
    }

    private static bool Matches(ApplicationUser user,ContactCodeChallenge row,bool requireConfirmed)
    {
        try{return Normalize(row.Channel,row.Channel=="email"?user.Email:user.PhoneNumber)==row.Destination
            &&(!requireConfirmed||(row.Channel=="email"?user.EmailConfirmed:user.PhoneNumberConfirmed));}
        catch(PasswordResetException){return false;}
    }

    public Task<bool> CompleteRecoveryAsync(Guid id,string code,string password,CancellationToken ct)
        =>db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
        {
            db.ChangeTracker.Clear();
            var boundUser=await db.ContactCodeChallenges.AsNoTracking().Where(c=>c.Id==id).Select(c=>c.UserId).SingleOrDefaultAsync(ct);
            if(boundUser is null)return false;
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var user=await db.Users.FromSqlInterpolated($"SELECT * FROM \"AspNetUsers\" WHERE \"Id\"={boundUser} FOR UPDATE").SingleOrDefaultAsync(ct);
            var row=await db.ContactCodeChallenges.FromSqlInterpolated($"SELECT * FROM \"ContactCodeChallenges\" WHERE \"Id\"={id} FOR UPDATE").SingleOrDefaultAsync(ct);
            if(user is null||row is null||row.Purpose!="recovery"||!await EligibleAsync(user)||row.SecurityStamp!=user.SecurityStamp||!Matches(user,row,true))return false;
            if(!ValidateCode(row,code)){await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return false;}
            if(await users.CheckPasswordAsync(user,password))throw new PasswordResetException(400,"新密码不能与原密码相同。");
            var token=await users.GeneratePasswordResetTokenAsync(user);
            var changed=await users.ResetPasswordAsync(user,token,password);
            if(!changed.Succeeded)throw new PasswordResetException(400,"新密码不符合要求："+string.Join("；",changed.Errors.Select(e=>e.Description)));
            user.PasswordResetRequired=false;user.LockoutEnd=null;user.AccessFailedCount=0;
            if(!(await users.UpdateAsync(user)).Succeeded)throw new PasswordResetException(409,"账号状态已变化，请重新操作。");
            row.ConsumedOnUtc=DateTime.UtcNow;
            await db.ContactCodeChallenges.Where(c=>c.UserId==user.Id&&c.Id!=id&&c.ConsumedOnUtc==null)
                .ExecuteUpdateAsync(u=>u.SetProperty(c=>c.ConsumedOnUtc,DateTime.UtcNow),ct);
            await db.CustomerPasswordResets.Where(c=>c.UserId==user.Id&&c.ConsumedOnUtc==null)
                .ExecuteUpdateAsync(u=>u.SetProperty(c=>c.ConsumedOnUtc,DateTime.UtcNow),ct);
            await db.AccountSessions.Where(s=>s.UserId==user.Id&&s.RevokedOnUtc==null)
                .ExecuteUpdateAsync(u=>u.SetProperty(s=>s.RevokedOnUtc,DateTime.UtcNow),ct);
            db.AccountSecurityEvents.Add(new(){UserId=user.Id,Kind="contact_password_reset_completed",Allowed=true,Details=row.Channel});
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            try{await sessions.RevokeAsync(user.Id,null,"contact_password_reset",ct);}
            catch(Exception ex){logger.LogWarning("密码找回后的协议会话清理失败；旧令牌已失效。类型 {FailureType}",ex.GetType().Name);}
            return true;
        });
}

public sealed record ContactCodeResult(Guid ChallengeId,string Message,int ExpiresIn);
public sealed record ContactVerificationResult(string VerificationToken,string Message);
