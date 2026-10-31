#nullable enable
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;

namespace eShop.Identity.API.Services;

public sealed class AccessTokenValidator(IConfiguration configuration)
{
    private const string DefaultIdentityUrl = "https://localhost:5243";
    private string IdentityUrl => configuration["Identity:Url"] ?? DefaultIdentityUrl;

    private readonly IConfigurationManager<OpenIdConnectConfiguration> _configuration = new ConfigurationManager<OpenIdConnectConfiguration>(
        $"{configuration["Identity:Url"] ?? DefaultIdentityUrl}/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever(),
        new HttpDocumentRetriever(new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator }) { Timeout = TimeSpan.FromSeconds(10) }) { RequireHttps = false });

    public async Task<ClaimsPrincipal?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var metadata = await _configuration.GetConfigurationAsync(cancellationToken);
            var parameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = metadata.SigningKeys,
                ValidateIssuer = true,
                ValidIssuers = [metadata.Issuer, IdentityUrl],
                ValidateAudience = false,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(1)
            };
            return new JwtSecurityTokenHandler().ValidateToken(token, parameters, out _);
        }
        catch { return null; }
    }
}
