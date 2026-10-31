#nullable enable
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/users")]
[Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformAdminUsersController(UserManager<ApplicationUser> userManager) : ControllerBase
{
    [HttpPost("{userId}/reset-password")]
    public async Task<IActionResult> ResetPassword(string userId, ResetPasswordRequest request)
    {
        var user = await userManager.FindByIdAsync(userId) ?? await userManager.FindByNameAsync(userId);
        if (user is null)
            return NotFound(new { message = "客户不存在。" });

        var password = string.IsNullOrWhiteSpace(request.NewPassword) ? "123456" : request.NewPassword;
        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var result = await userManager.ResetPasswordAsync(user, token, password);
        if (!result.Succeeded)
            return BadRequest(new { message = "密码不符合当前密码策略。", errors = result.Errors.Select(error => error.Description) });

        return Ok(new { message = "密码已复位。", userId, temporaryPassword = password });
    }
}

public sealed record ResetPasswordRequest(string? NewPassword = "123456");
