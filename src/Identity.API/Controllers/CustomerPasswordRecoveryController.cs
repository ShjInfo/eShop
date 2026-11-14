namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/auth/password-reset")]
public sealed class CustomerPasswordRecoveryController(CustomerPasswordResetService resets):ControllerBase
{
    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Complete(CompleteCustomerPasswordReset request,CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        if(request.NewPassword!=request.ConfirmPassword)return BadRequest(new{detail="两次输入的新密码不一致。"});
        try
        {
            return await resets.CompleteAsync(request.UserName,request.ResetCode,request.NewPassword,ct)
                ?Ok(new{message="密码已设置，请使用新密码重新登录。"})
                :BadRequest(new{detail="用户名或复位码无效、已过期或尝试次数过多，请联系管理员重新复位。"});
        }
        catch(PasswordResetException ex){return StatusCode(ex.Status,new{detail=ex.Message});}
    }
}

public sealed record CompleteCustomerPasswordReset([Required,MaxLength(256)]string UserName,[Required,MaxLength(128)]string ResetCode,
    [Required,MinLength(8),MaxLength(1024)]string NewPassword,[Required,MaxLength(1024)]string ConfirmPassword);
