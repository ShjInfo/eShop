#nullable enable
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/users")]
[Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformAdminUsersController(CustomerPasswordResetService resets) : ControllerBase
{
    [HttpPost("{userId}/reset-password")]
    public async Task<IActionResult> ResetPassword(string userId, IssueCustomerPasswordReset request,CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        try{return Ok(await resets.IssueAsync(User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            userId,request.AdminPassword,request.Reason,ct));}
        catch(PasswordResetException ex){return StatusCode(ex.Status,new{detail=ex.Message});}
    }
}

public sealed record IssueCustomerPasswordReset([Required,MaxLength(1024)]string AdminPassword,[Required,MaxLength(2000)]string Reason);
