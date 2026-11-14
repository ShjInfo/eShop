#nullable enable
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
[Authorize]
public sealed class AccountPasswordController(UserManager<ApplicationUser> userManager,PersistentAccountSessions sessions) : ControllerBase
{
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        if (request.NewPassword != request.ConfirmPassword)
            return BadRequest(new { message = "两次输入的新密码不一致。" });
        var subject = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var user = string.IsNullOrWhiteSpace(subject) ? null : await userManager.FindByIdAsync(subject);
        if (user is null) return Unauthorized();
        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if(result.Succeeded)await sessions.RevokeAsync(user.Id,null,"password_changed",HttpContext.RequestAborted);
        return result.Succeeded ? Ok(new { message = "密码修改成功。" }) : BadRequest(new { message = "当前密码错误或新密码不符合策略。", errors = result.Errors.Select(x => x.Description) });
    }
}

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);
