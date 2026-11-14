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
public sealed class AccountLogoutController(AccountSessionService sessions,GuestAccountService guests) : ControllerBase
{
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest request, CancellationToken cancellationToken)
    {
        await HttpContext.SignOutAsync(IdentityServerConstants.DefaultCookieAuthenticationScheme);
        await sessions.RevokeAsync(User,cancellationToken);
        Response.Headers.CacheControl="no-store";

        var guest=await guests.GetAsync(request?.MachineId,null);
        var token=await sessions.CreateGuestAsync(guest,request?.MachineId,cancellationToken);
        return Ok(new
        {
            succeeded = true,
            guest = new { id = guest.Id, token = token.AccessToken, expiresAt = token.ExpiresAt }
        });
    }
}

public sealed record LogoutRequest(string MachineId);
