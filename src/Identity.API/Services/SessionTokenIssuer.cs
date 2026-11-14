using Duende.IdentityServer.Validation;

namespace eShop.Identity.API.Services;

/// <summary>Renews a verified MAUI session using current server-side roles and resource configuration.</summary>
public sealed class SessionTokenIssuer(IClientStore clients, IResourceValidator resources, ITokenService tokens,
    IProfileService profiles, IIssuerNameService issuerNames,IAccountPermissionStore permissions)
{
    public async Task<IssuedSessionToken> IssueAsync(ClaimsPrincipal verifiedSubject, string userId, IReadOnlyCollection<string> roles)
    {
        // A token from another client must not be exchanged for MAUI's permissions.
        if (verifiedSubject.FindFirst("client_id")?.Value != "maui")
            throw new UnauthorizedAccessException("会话不属于当前客户端。");
        var client = await clients.FindClientByIdAsync("maui");
        if (client is null || !client.Enabled) throw new UnauthorizedAccessException("客户端已停用。");
        var additional = verifiedSubject.Claims.Where(x => x.Type is "security_stamp" or "machine_id" or "eshop_session_id" or "session_expires_at").ToList();
        var subject = new IdentityServerUser(userId)
        {
            IdentityProvider = IdentityServerConstants.LocalIdentityProvider,
            AdditionalClaims = additional,
            AuthenticationTime = long.TryParse(verifiedSubject.FindFirst("auth_time")?.Value, out var authTime)
                ? DateTimeOffset.FromUnixTimeSeconds(authTime).UtcDateTime : DateTime.UtcNow,
            AuthenticationMethods = verifiedSubject.FindAll("amr").Select(x => x.Value).ToList()
        }.CreatePrincipal();
        var active = new IsActiveContext(subject, client, "SessionRenewal");
        await profiles.IsActiveAsync(active);
        if (!active.IsActive) throw new UnauthorizedAccessException("账号会话已失效。");
        var scopes = (await permissions.GetScopesAsync(roles)).Where(scope=>client.AllowedScopes.Contains(scope)).ToArray();
        var validated = await resources.ValidateRequestedResourcesAsync(new ResourceValidationRequest { Client = client, Scopes = scopes });
        if (!validated.Succeeded) throw new InvalidOperationException("会话资源配置无效。");
        var request = new ValidatedTokenRequest
        {
            Client = client, ClientId = client.ClientId, Subject = subject, AccessTokenLifetime = verifiedSubject.HasClaim(x=>x.Type==AccountPermissions.SessionClaim)&&!roles.Contains("Guests")
                ? Math.Min(client.AccessTokenLifetime, 900) : client.AccessTokenLifetime,
            IssuerName = await issuerNames.GetCurrentAsync(),
            ValidatedResources = validated
        };
        var token = await tokens.CreateAccessTokenAsync(new TokenCreationRequest
        {
            Subject = subject, ValidatedResources = validated, ValidatedRequest = request
        });
        // Session metadata is set by this service after credential verification, independent of OIDC resource claim filtering.
        foreach(var claim in additional.Where(x=>x.Type is "eshop_session_id" or "session_expires_at"))
        {
            foreach(var previous in token.Claims.Where(x=>x.Type==claim.Type).ToArray())token.Claims.Remove(previous);
            token.Claims.Add(claim);
        }
        var value = await tokens.CreateSecurityTokenAsync(token);
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(
            new DateTimeOffset(DateTime.SpecifyKind(token.CreationTime, DateTimeKind.Utc)).ToUnixTimeSeconds() + token.Lifetime);
        return new IssuedSessionToken(value, expiresAt, Math.Max(0, (int)Math.Floor((expiresAt - DateTimeOffset.UtcNow).TotalSeconds)));
    }
}

public sealed record IssuedSessionToken(string AccessToken, DateTimeOffset ExpiresAt, int ExpiresIn);
