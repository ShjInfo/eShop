using Duende.IdentityServer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Net.Http.Headers;
using System.Text.Json;
using System.IdentityModel.Tokens.Jwt;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
public sealed class AccountLogoutController : ControllerBase
{
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest request, CancellationToken cancellationToken)
    {
        await HttpContext.SignOutAsync(IdentityServerConstants.DefaultCookieAuthenticationScheme);

        using var client = new HttpClient { BaseAddress = new Uri($"{Request.Scheme}://{Request.Host}") };
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "guest",
            ["client_id"] = "maui",
            ["client_secret"] = "secret",
            ["scope"] = "openid profile roles basket orders",
            ["machine_id"] = request?.MachineId ?? "unidentified"
        });
        using var tokenResponse = await client.PostAsync("/connect/token", content, cancellationToken);
        if (!tokenResponse.IsSuccessStatusCode)
            return StatusCode((int)tokenResponse.StatusCode, new { succeeded = false });

        using var document = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(cancellationToken));
        var accessToken = document.RootElement.GetProperty("access_token").GetString();
        var expiresIn = document.RootElement.TryGetProperty("expires_in", out var expires)
            ? expires.GetInt32()
            : 900;
        if (string.IsNullOrWhiteSpace(accessToken))
            return StatusCode(StatusCodes.Status502BadGateway, new { succeeded = false });

        var subject = new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Subject;
        return Ok(new
        {
            succeeded = true,
            guest = new { id = subject, token = accessToken, expiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn) }
        });
    }
}

public sealed record LogoutRequest(string MachineId);
