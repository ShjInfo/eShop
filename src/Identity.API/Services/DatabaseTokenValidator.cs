using Duende.IdentityServer.Validation;

namespace eShop.Identity.API.Services;

// Runs after Duende's signature/lifetime validation, including /connect/introspect.
public sealed class DatabaseTokenValidator(AccountSessionAuthority authority,ApplicationDbContext db,
    IHttpContextAccessor http,ILogger<DatabaseTokenValidator> logger) : ICustomTokenValidator
{
    public async Task<TokenValidationResult> ValidateAccessTokenAsync(TokenValidationResult result)
    {
        if (result.IsError) return result;
        var current = await authority.ProjectAsync(new ClaimsPrincipal(new ClaimsIdentity(result.Claims, "Bearer")), CancellationToken.None);
        if (current is null) { result.IsError = true; result.Error = "invalid_token"; }
        else result.Claims = current.Claims.Select(c => c.Type == ClaimTypes.Role ? new Claim("role", c.Value) : c).ToArray();
        try
        {
            var request=http.HttpContext?.Request;
            var required=request?.Headers["X-Authorization-Permission"].ToString();
            var resource=request?.Headers["X-Authorization-Resource"].ToString()??"";
            var allowed=current is not null && (string.IsNullOrEmpty(required)||current.HasClaim("scope",required));
            Guid.TryParse(current?.FindFirst(AccountPermissions.SessionClaim)?.Value,out var sessionId);
            db.AccountSecurityEvents.Add(new(){UserId=current?.FindFirst("sub")?.Value,SessionId=sessionId==Guid.Empty?null:sessionId,
                Kind="token_introspected",Allowed=allowed,Details=$"{resource[..Math.Min(resource.Length,1200)]}; required={required}"});
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // Auditing is best effort. A database hiccup must never turn a valid token into
            // a platform-wide 401, so the validation decision above is returned unchanged.
            logger.LogWarning(ex, "令牌审计写入失败，已忽略。");
            db.ChangeTracker.Clear();
        }
        return result;
    }
    public Task<TokenValidationResult> ValidateIdentityTokenAsync(TokenValidationResult result) => Task.FromResult(result);
}
