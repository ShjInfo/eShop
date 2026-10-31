#nullable enable
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
[Authorize]
public sealed class AccountPasswordController(UserManager<ApplicationUser> userManager) : ControllerBase
{
    [HttpPost("logout")]
    public IActionResult Logout() => Ok(new { message = "已切换为游客状态。" });

    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        if (request.NewPassword != request.ConfirmPassword)
            return BadRequest(new { message = "两次输入的新密码不一致。" });
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Unauthorized();
        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        return result.Succeeded ? Ok(new { message = "密码修改成功。" }) : BadRequest(new { message = "当前密码错误或新密码不符合策略。", errors = result.Errors.Select(x => x.Description) });
    }
}

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);
