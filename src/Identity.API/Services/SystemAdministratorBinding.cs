using eShop.ServiceDefaults;

namespace eShop.Identity.API.Services;

public static class SystemAdministratorBinding
{
    public static async Task EnsureAsync(UserManager<ApplicationUser> users, ApplicationUser admin, Guid personGuid)
    {
        if (!string.Equals(admin.UserName, SystemAdministrator.UserName, StringComparison.OrdinalIgnoreCase)
            || !await users.IsInRoleAsync(admin, SystemAdministrator.Role) || personGuid == Guid.Empty)
            throw new InvalidOperationException("系统管理员人员关联只允许用于内置 admin 账号。");
        var value = personGuid.ToString("D");
        var claims = (await users.GetClaimsAsync(admin)).Where(claim => claim.Type == "global_person_id").ToArray();
        if (claims.Any(claim => Guid.TryParse(claim.Value, out var existing) && existing != Guid.Empty && existing != personGuid))
            throw new InvalidOperationException("admin 已有不同的人员关联，请核对两端 SystemAdministrator:PersonGuid，不能自动改绑已有身份。");
        if ((await users.GetUsersForClaimAsync(new Claim("global_person_id", value))).Any(user => user.Id != admin.Id))
            throw new InvalidOperationException("系统管理员人员已被其他账号关联，不能自动转移客户或店主身份。");
        if (claims.Length == 1 && claims[0].Value == value) return;
        if (claims.Length != 0) Check(await users.RemoveClaimsAsync(admin, claims));
        Check(await users.AddClaimAsync(admin, new Claim("global_person_id", value)));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException(string.Join("；", result.Errors.Select(error => error.Description)));
    }
}
