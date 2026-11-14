using Microsoft.AspNetCore.RateLimiting;
using System.Diagnostics;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/contact")]
[EnableRateLimiting("ContactRecovery")]
public sealed class ContactRecoveryController(ContactVerificationService contacts,IConfiguration configuration):ControllerBase
{
    [HttpPost("registration/send")]
    [AllowAnonymous]
    public Task<IActionResult> SendRegistration(ContactCodeRequest request,CancellationToken ct)
        =>RunAsync(async()=>await contacts.RequestRegistrationAsync(request.Channel,request.Destination,ct));

    [HttpPost("binding/send")]
    [Authorize]
    public Task<IActionResult> SendBinding(BindingCodeRequest request,CancellationToken ct)
        =>RunAsync(async()=>await contacts.RequestBindingAsync(Subject,request.Channel,ct));

    [HttpPost("verify")]
    [AllowAnonymous]
    public Task<IActionResult> Verify(VerifyContactCode request,CancellationToken ct)
        =>RunAsync(async()=>await contacts.VerifyAsync(request.ChallengeId,request.Code,Subject,ct)
            ??throw new PasswordResetException(400,"验证码无效、已过期或尝试次数过多，请重新获取。"));

    [HttpPost("recovery/send")]
    [AllowAnonymous]
    public Task<IActionResult> SendRecovery(ContactCodeRequest request,CancellationToken ct)
        =>RunPaddedAsync(async()=>await contacts.RequestRecoveryAsync(request.Channel,request.Destination,ct),ct);

    [HttpPost("recovery/complete")]
    [AllowAnonymous]
    public Task<IActionResult> Complete(CompleteContactRecovery request,CancellationToken ct)
        =>RunPaddedAsync(async()=>
        {
            if(request.NewPassword!=request.ConfirmPassword)throw new PasswordResetException(400,"两次新密码不一致。");
            if(!await contacts.CompleteRecoveryAsync(request.ChallengeId,request.Code,request.NewPassword,ct))
                throw new PasswordResetException(400,"验证码无效、已过期或账号不可用，请重新获取或联系管理员。");
            return new{message="密码已设置，请使用新密码重新登录。"};
        },ct);

    private async Task<IActionResult> RunPaddedAsync(Func<Task<object>> action,CancellationToken ct)
    {
        var started=Stopwatch.StartNew();
        var response=await RunAsync(action);
        // Also pad completion, so probing a dummy challenge cannot reveal whether an account was found.
        var remaining=TimeSpan.FromMilliseconds(500)-started.Elapsed;
        if(remaining>TimeSpan.Zero)await Task.Delay(remaining,ct);
        return response;
    }

    private string Subject=>User.FindFirst("sub")?.Value??User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private async Task<IActionResult> RunAsync(Func<Task<object>> action)
    {
        Response.Headers.CacheControl="no-store";
        if(!configuration.GetValue<bool>("RecoveryDelivery:Enabled"))
            return StatusCode(503,new{detail="手机和邮箱验证码服务暂未开放，请联系管理员核实身份后手工复位密码。"});
        try{return Ok(await action());}
        catch(PasswordResetException ex){return StatusCode(ex.Status,new{detail=ex.Message});}
    }
}

public sealed record ContactCodeRequest([Required,RegularExpression("^(email|sms)$")]string Channel,[Required,MaxLength(320)]string Destination);
public sealed record BindingCodeRequest([Required,RegularExpression("^(email|sms)$")]string Channel);
public sealed record VerifyContactCode(Guid ChallengeId,[Required,MaxLength(16)]string Code);
public sealed record CompleteContactRecovery(Guid ChallengeId,[Required,MaxLength(16)]string Code,
    [Required,MinLength(8),MaxLength(1024)]string NewPassword,[Required,MaxLength(1024)]string ConfirmPassword);
