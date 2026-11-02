using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
public sealed class AccountSessionController(eShop.Identity.API.Data.ApplicationDbContext db) : ControllerBase
{
    [HttpPost("session")]
    [AllowAnonymous]
    public async Task<IActionResult> Synchronize([FromBody] SessionSyncRequest request, CancellationToken cancellationToken)
    {
        var bearer = Request.Headers.Authorization.ToString();
        if (bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var accessToken = bearer[7..].Trim();
            try
            {
                var jwt = new JwtSecurityTokenHandler().ReadJwtToken(accessToken);
                var subject = jwt.Subject;
                if (!string.IsNullOrWhiteSpace(subject) && jwt.ValidTo > DateTime.UtcNow)
                {
                    var existing = await db.Users.FindAsync(new object[] { subject }, cancellationToken);
                    var machineId = request?.MachineId?.Trim();
                    if (existing is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(machineId)) existing.MachineId = machineId;
                        existing.FirstActivedTime ??= DateTime.UtcNow;
                        existing.LastActivityAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    return Ok(new
                    {
                        access_token = accessToken,
                        expires_in = Math.Max(1, (int)(jwt.ValidTo - DateTime.UtcNow).TotalSeconds),
                        subject,
                        is_guest = jwt.Claims.Any(c => c.Type == "guest" && c.Value.Equals("true", StringComparison.OrdinalIgnoreCase))
                    });
                }
            }
            catch (ArgumentException)
            {
                // Fall through and establish a new backend-owned guest session.
            }
        }

        var registeredForMachine = !string.IsNullOrWhiteSpace(request?.MachineId) && await db.Users.AnyAsync(x => x.MachineId == request.MachineId && x.RegisteredAt != null && x.GuestExpiresAt == null, cancellationToken);
        using var client = new HttpClient { BaseAddress = new Uri($"{Request.Scheme}://{Request.Host}") };
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "guest",
            ["client_id"] = "maui",
            ["client_secret"] = "secret",
            ["scope"] = "openid profile roles basket orders",
            ["machine_id"] = request?.MachineId ?? "unidentified"
        });
        using var response = await client.PostAsync("/connect/token", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return StatusCode((int)response.StatusCode, new { succeeded = false });

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var token = document.RootElement.GetProperty("access_token").GetString();
        var expiresIn = document.RootElement.TryGetProperty("expires_in", out var expires) ? expires.GetInt32() : 900;
        if (string.IsNullOrWhiteSpace(token))
            return StatusCode(StatusCodes.Status502BadGateway, new { succeeded = false });

        var subjectId = new JwtSecurityTokenHandler().ReadJwtToken(token).Subject;
        return Ok(new { access_token = token, expires_in = expiresIn, subject = subjectId, is_guest = true, registered_for_machine = registeredForMachine });
    }
}

public sealed record SessionSyncRequest(string MachineId);
