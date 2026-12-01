namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/customers")]
[Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformCustomerDirectoryController(ApplicationDbContext db, UserManager<ApplicationUser> users) : ControllerBase
{
    [HttpGet("registration-count")]
    public async Task<IActionResult> RegistrationCount(DateOnly before, CancellationToken ct)
    {
        if (!await IsCurrentPlatformAdminAsync()) return Forbid();
        if (before.Year < 2000) return BadRequest();
        Response.Headers.CacheControl = "no-store";
        var cutoff = new DateTimeOffset(before.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8)).UtcDateTime;
        var bindings = await (from user in RegisteredCustomers().Where(u => u.RegisteredAt == null || u.RegisteredAt < cutoff)
                              join binding in db.AccountPersonBindings on user.Id equals binding.UserId into matches
                              from binding in matches.DefaultIfEmpty()
                              select binding == null ? (Guid?)null : binding.PersonGuid).ToArrayAsync(ct);
        return Ok(new { total = bindings.Length, people = bindings.OfType<Guid>().ToArray() });
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct, int page = 1, int pageSize = 50)
    {
        if (!await IsCurrentPlatformAdminAsync()) return Forbid();
        if (page < 1 || pageSize < 1 || pageSize > 100 || page > int.MaxValue / pageSize)
            return BadRequest(new { detail = "分页参数无效，每页最多 100 条。" });

        Response.Headers.CacheControl = "no-store";
        var now = DateTimeOffset.UtcNow;
        // 与日志、活动两个目录保持同一套分页契约：先算总数，再按稳定排序取当页。
        // 排序必须包含唯一的 Id 作次序键 —— 只按 UserName 排时同名用户顺序不定，翻页会重复或漏行。
        var eligible = RegisteredCustomers();
        var total = await eligible.CountAsync(ct);
        var rows = await (from user in eligible
                          join binding in db.AccountPersonBindings on user.Id equals binding.UserId into bindings
                          from binding in bindings.DefaultIfEmpty()
                          orderby user.UserName, user.Id
                          select new IdentityCustomerSummary(user.Id, binding == null ? null : (Guid?)binding.PersonGuid,
                              user.UserName, user.Email, user.LockoutEnd == null || user.LockoutEnd <= now)
                          {
                              NormalizedUserName=user.NormalizedUserName,NormalizedEmail=user.NormalizedEmail,
                              EmailConfirmed=user.EmailConfirmed,PhoneNumber=user.PhoneNumber,PhoneNumberConfirmed=user.PhoneNumberConfirmed,
                              TwoFactorEnabled=user.TwoFactorEnabled,LockoutEnabled=user.LockoutEnabled,LockoutEnd=user.LockoutEnd,
                              AccessFailedCount=user.AccessFailedCount,Name=user.Name,LastName=user.LastName,AddressId=user.AddressId,
                              MachineId=user.MachineId,RegisteredAt=user.RegisteredAt,FirstActivedTime=user.FirstActivedTime,
                              LastActivityAt=user.LastActivityAt,GuestExpiresAt=user.GuestExpiresAt,LastUsernameChangedAt=user.LastUsernameChangedAt,
                              AccTimeSpan=user.AccTimeSpan,MaskedCardNumber=MaskCardNumber(user.CardNumber),CardType=user.CardType,
                              CardHolderName=user.CardHolderName,Expiration=user.Expiration,
                              HasCardSecurityNumber=user.CardNumber!="NOT_CONFIGURED"&&user.SecurityNumber!=null&&user.SecurityNumber!="",
                              HasPassword=user.PasswordHash!=null&&user.PasswordHash!="",
                              HasSecurityStamp=user.SecurityStamp!=null&&user.SecurityStamp!="",
                              HasConcurrencyStamp=user.ConcurrencyStamp!=null&&user.ConcurrencyStamp!=""
                          }).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        // 角色只查当页这些人，而不必为全表用户拉一遍。
        var ids=rows.Select(row=>row.Id).ToArray();
        var memberships=await (from membership in db.UserRoles.AsNoTracking()
                               join role in db.Roles on membership.RoleId equals role.Id
                               where ids.Contains(membership.UserId)
                               select new {membership.UserId,role.Name}).ToListAsync(ct);
        var roles=memberships.GroupBy(membership=>membership.UserId).ToDictionary(group=>group.Key,
            group=>group.Select(membership=>membership.Name).Where(name=>name!=null).OrderBy(name=>name).ToArray());
        rows=rows.Select(row=>row with{Roles=roles.GetValueOrDefault(row.Id)??[]}).ToList();
        return Ok(new IdentityCustomerPage(rows, total, page, pageSize));
    }

    private async Task<bool> IsCurrentPlatformAdminAsync()
    {
        var actorId = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var actor = string.IsNullOrWhiteSpace(actorId) ? null : await users.FindByIdAsync(actorId);
        return actor is not null && !(actor.LockoutEnd > DateTimeOffset.UtcNow)
            && await users.IsInRoleAsync(actor, "PlatformAdministrators")
            && await users.IsInRoleAsync(actor, "Registered") && !await users.IsInRoleAsync(actor, "Guests");
    }

    private IQueryable<ApplicationUser> RegisteredCustomers()
    {
        var registered = from membership in db.UserRoles
                         join role in db.Roles on membership.RoleId equals role.Id
                         where role.NormalizedName == "REGISTERED"
                         select membership.UserId;
        var guests = from membership in db.UserRoles
                     join role in db.Roles on membership.RoleId equals role.Id
                     where role.NormalizedName == "GUESTS"
                     select membership.UserId;
        return db.Users.AsNoTracking().Where(user => registered.Contains(user.Id) && !guests.Contains(user.Id));
    }

    private static string MaskCardNumber(string number)
    {
        if(string.IsNullOrWhiteSpace(number)||number=="NOT_CONFIGURED")return null;
        var digits=new string(number.Where(char.IsDigit).ToArray());
        return digits.Length>=4 ? "**** "+digits[^4..] : "****";
    }
}

// 与 PlatformLogPage / PlatformActivityPage 同构的分页信封，客户端按同一套契约反序列化。
public sealed record IdentityCustomerPage(List<IdentityCustomerSummary> Items, int TotalCount, int Page, int PageSize);

public sealed record IdentityCustomerSummary(string Id, Guid? PersonGuid, string Username, string Email, bool Active)
{
    public string NormalizedUserName{get;init;}
    public string NormalizedEmail{get;init;}
    public bool EmailConfirmed{get;init;}
    public string PhoneNumber{get;init;}
    public bool PhoneNumberConfirmed{get;init;}
    public bool TwoFactorEnabled{get;init;}
    public bool LockoutEnabled{get;init;}
    public DateTimeOffset? LockoutEnd{get;init;}
    public int AccessFailedCount{get;init;}
    public string Name{get;init;}
    public string LastName{get;init;}
    public Guid? AddressId{get;init;}
    public string MachineId{get;init;}
    public DateTime? RegisteredAt{get;init;}
    public DateTime? FirstActivedTime{get;init;}
    public DateTime LastActivityAt{get;init;}
    public DateTime? GuestExpiresAt{get;init;}
    public DateTime? LastUsernameChangedAt{get;init;}
    public TimeSpan AccTimeSpan{get;init;}
    public string MaskedCardNumber{get;init;}
    public int CardType{get;init;}
    public string CardHolderName{get;init;}
    public string Expiration{get;init;}
    public bool HasCardSecurityNumber{get;init;}
    public bool HasPassword{get;init;}
    public bool HasSecurityStamp{get;init;}
    public bool HasConcurrencyStamp{get;init;}
    public string[] Roles{get;init;}=[];
}
