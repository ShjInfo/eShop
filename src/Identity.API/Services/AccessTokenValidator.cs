#nullable enable
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;

namespace eShop.Identity.API.Services;

public sealed class AccessTokenValidator(IConfiguration configuration,IKeyMaterialService keys,AccountSessionAuthority authority)
{
    private const string DefaultIdentityUrl = "https://localhost:5243";
    private string IdentityUrl => configuration["Identity:Url"] ?? DefaultIdentityUrl;

    public async Task<ClaimsPrincipal?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var validationKeys = (await keys.GetValidationKeysAsync()).Select(key=>key.Key).ToArray();
            var parameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = validationKeys,
                ValidateIssuer = true,
                ValidIssuers = [PublicIdentityEndpoint.GetIssuer(configuration), IdentityUrl],
                ValidateAudience = false,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(1)
            };
            var principal=new JwtSecurityTokenHandler{MapInboundClaims=false}.ValidateToken(token, parameters, out _);
            return await authority.ProjectAsync(principal,cancellationToken);
        }
        catch (Exception ex) when(ex is SecurityTokenException or ArgumentException) { return null; }
    }
}
