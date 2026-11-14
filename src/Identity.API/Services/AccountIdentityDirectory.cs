namespace eShop.Identity.API.Services;

/// <summary>The account id stays the JWT subject. This constrained directory owns its immutable platform-person association.</summary>
public sealed class AccountIdentityDirectory(ApplicationDbContext db, UserManager<ApplicationUser> users)
{
    public Task<Guid> EnsureAsync(ApplicationUser user, Guid? requested = null, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is not null) return BindCoreAsync(user, requested, ct);
        return EnsureOutsideTransactionAsync(user,requested,ct);
    }

    private async Task<Guid> EnsureOutsideTransactionAsync(ApplicationUser user,Guid? requested,CancellationToken ct)
    {
        var existing=await db.AccountPersonBindings.AsNoTracking().SingleOrDefaultAsync(x=>x.UserId==user.Id,ct);
        if(existing is not null)
        {
            if(requested.HasValue&&requested!=existing.PersonGuid)throw new InvalidOperationException("不能更换账号已有的人员身份。");
            return existing.PersonGuid;
        }
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var id = await BindCoreAsync(user, requested, ct);
            await tx.CommitAsync(ct);
            return id;
        });
    }

    private async Task<Guid> BindCoreAsync(ApplicationUser user, Guid? requested, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(751028901)", ct);
        var stored = await db.AccountPersonBindings.SingleOrDefaultAsync(x => x.UserId == user.Id, ct);
        var legacy = (await users.GetClaimsAsync(user)).Where(x => x.Type == "global_person_id").ToArray();
        var ids = legacy.Select(x => Guid.TryParse(x.Value, out var id) && id != Guid.Empty ? id
            : throw new InvalidOperationException("原有人员关联无效，需要核查，不能自动覆盖。" )).Distinct().ToArray();
        if (ids.Length > 1) throw new InvalidOperationException("账号存在冲突的人员关联。" );
        var person = stored?.PersonGuid ?? ids.SingleOrDefault();
        if (person == Guid.Empty) person = requested ?? (Guid.TryParse(user.Id, out var ownId) && ownId != Guid.Empty ? ownId : Guid.NewGuid());
        if (person == Guid.Empty || requested.HasValue && requested != person || ids.Length == 1 && ids[0] != person)
            throw new InvalidOperationException("不能更换账号已有的人员身份。" );
        if (await db.AccountPersonBindings.AnyAsync(x => x.UserId != user.Id && x.PersonGuid == person, ct))
            throw new InvalidOperationException("平台人员已关联其他账号。" );
        var otherValues = await db.UserClaims.AsNoTracking().Where(x => x.UserId != user.Id && x.ClaimType == "global_person_id").Select(x => x.ClaimValue).ToListAsync(ct);
        if (otherValues.Any(value => Guid.TryParse(value, out var other) && other == person))
            throw new InvalidOperationException("原有平台人员已关联其他账号。" );
        if (stored is null)
        {
            db.AccountPersonBindings.Add(new() { UserId = user.Id, PersonGuid = person });
            db.AccountSecurityEvents.Add(new(){UserId=user.Id,PersonGuid=person,Kind="person_bound",Allowed=true,Details=ids.Length==1?"legacy association preserved":"new stable association"});
        }
        await db.SaveChangesAsync(ct);
        // Compatibility projection for existing tools; new code reads the constrained directory first.
        if (legacy.Length == 0)
        {
            var result = await users.AddClaimAsync(user, new Claim("global_person_id", person.ToString("D")));
            if (!result.Succeeded) throw new InvalidOperationException("无法同步人员身份兼容投影。" );
        }
        return person;
    }
}
