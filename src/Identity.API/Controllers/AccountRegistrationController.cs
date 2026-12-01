using System.ComponentModel.DataAnnotations;
using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using eShop.Identity.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
public sealed class AccountRegistrationController(UserManager<ApplicationUser> users, ApplicationDbContext db, AccessTokenValidator tokenValidator,ContactVerificationService contacts) : Controller
{
    [HttpGet("/Account/Register", Name = "WebRegistration")]
    [AllowAnonymous]
    public IActionResult RegistrationPage(string returnUrl)
        => View("~/Views/Account/Register.cshtml", new WebRegistrationInput { ReturnUrl = SafeReturnUrl(returnUrl) });

    [HttpPost("/Account/Register")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitRegistration([FromForm] WebRegistrationInput input)
    {
        input.ReturnUrl = SafeReturnUrl(input.ReturnUrl);
        ModelState.Remove(nameof(input.ReturnUrl));

        if (string.IsNullOrWhiteSpace(input.UserName) || input.UserName.Trim().Length > 256)
            ModelState.AddModelError(nameof(input.UserName), "请输入用户名（最多 256 个字符）。");
        if (string.IsNullOrWhiteSpace(input.Password))
            ModelState.AddModelError(nameof(input.Password), "请输入密码。");
        if (string.IsNullOrWhiteSpace(input.ConfirmPassword) || input.Password != input.ConfirmPassword)
            ModelState.AddModelError(nameof(input.ConfirmPassword), "请再次输入相同的密码。");

        if (ModelState.IsValid)
        {
            var result = await Register(new RegisterRequest(input.UserName, input.Password, input.ConfirmPassword));
            if (result is OkObjectResult)
            {
                TempData["RegistrationSucceeded"] = true;
                return RedirectToAction("Login", "Account", new { returnUrl = input.ReturnUrl });
            }

            ModelState.AddModelError(string.Empty, result is ConflictObjectResult
                ? "该用户名已被使用，请换一个。"
                : "请检查用户名是否符合规则，以及密码是否满足下方要求。");
        }

        return View("~/Views/Account/Register.cshtml", input);
    }

    private string SafeReturnUrl(string returnUrl) => Url.IsLocalUrl(returnUrl) ? returnUrl : null;

    [HttpPost("username")]
    [AllowAnonymous]
    public async Task<IActionResult> UpdateUsername(UpdateUsernameRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.UserName)) return BadRequest("用户名不能为空");
        var bearer = Request.Headers.Authorization.ToString();
        if (!bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Unauthorized();
        var principal = await tokenValidator.ValidateAsync(bearer[7..].Trim(), HttpContext.RequestAborted);
        var subject = principal?.FindFirst("sub")?.Value
            ?? principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
            ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var user = string.IsNullOrWhiteSpace(subject) ? null : await users.FindByIdAsync(subject);
        if (user is null) return Unauthorized();
        var normalized = request.UserName.Trim();
        var review = UsernameReviewPolicy.Review(normalized);
        if (!review.Approved)
            return UnprocessableEntity(new { message = review.Message });
        if (string.Equals(user.UserName, normalized, StringComparison.OrdinalIgnoreCase)) return Ok(new { userId = user.Id, message = "用户名未变化" });
        if(string.Equals(user.UserName,SystemAdministrator.UserName,StringComparison.OrdinalIgnoreCase))return BadRequest("系统管理员账号名称不能修改。");
        if (user.LastUsernameChangedAt.HasValue && DateTime.UtcNow < user.LastUsernameChangedAt.Value.AddYears(3))
            return Conflict($"用户名修改冷却至 {user.LastUsernameChangedAt.Value.AddYears(3):O}");
        var other = await users.FindByNameAsync(normalized);
        if (other is not null && other.Id != user.Id) return Conflict("用户名已存在");
        db.UsernameHistories.Add(new UsernameHistory { UserId = user.Id, UserName = normalized, ChangedAt = DateTime.UtcNow });
        user.UserName = normalized;
        user.NormalizedUserName = normalized.ToUpperInvariant();
        user.LastUsernameChangedAt = DateTime.UtcNow;
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return BadRequest(result.Errors.Select(x => x.Description));
        await db.SaveChangesAsync();
        return Ok(new { userId = user.Id, message = "用户名已更新" });
    }

    [HttpPost("profile")]
    [AllowAnonymous]
    public async Task<IActionResult> UpdateProfile(UpdateProfileRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Nickname)) return BadRequest("昵称不能为空");
        if (!string.IsNullOrWhiteSpace(request.Email) && !new EmailAddressAttribute().IsValid(request.Email)) return BadRequest("邮箱格式不正确");
        if (!string.IsNullOrWhiteSpace(request.PhoneNumber) && request.PhoneNumber.Trim().Length > 30) return BadRequest("联系电话长度不能超过 30 位");

        var bearer = Request.Headers.Authorization.ToString();
        if (!bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Unauthorized();
        var principal = await tokenValidator.ValidateAsync(bearer[7..].Trim(), HttpContext.RequestAborted);
        var subject = principal?.FindFirst("sub")?.Value
            ?? principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
            ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var user = string.IsNullOrWhiteSpace(subject) ? null : await users.FindByIdAsync(subject);
        if (user is null) return Unauthorized();

        var email=request.Email?.Trim()??"";
        string phone;
        try{phone=string.IsNullOrWhiteSpace(request.PhoneNumber)?"":request.PhoneNumber.Trim()==user.PhoneNumber
            ?user.PhoneNumber:ContactVerificationService.Normalize("sms",request.PhoneNumber);}
        catch(PasswordResetException ex){return BadRequest(new{detail=ex.Message});}
        user.Name = request.Nickname.Trim();
        if(!string.Equals(user.Email,email,StringComparison.OrdinalIgnoreCase))user.EmailConfirmed=false;
        if(user.PhoneNumber!=phone)user.PhoneNumberConfirmed=false;
        user.Email=email;
        user.PhoneNumber=phone;

        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return BadRequest(result.Errors.Select(x => x.Description));
        return Ok(new { userId = user.Id, message = "个人资料已更新" });
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>
            {
                db.ChangeTracker.Clear();
                await using var tx=await db.Database.BeginTransactionAsync(HttpContext.RequestAborted);
                await contacts.ConsumeRegistrationAsync("email",request.Email,request.EmailVerificationToken,HttpContext.RequestAborted);
                await contacts.ConsumeRegistrationAsync("sms",request.PhoneNumber,request.PhoneVerificationToken,HttpContext.RequestAborted);
                var result=await RegisterCoreAsync(request);
                if(result is OkObjectResult)await tx.CommitAsync(HttpContext.RequestAborted);
                return result;
            });
        }
        catch(PasswordResetException ex){return StatusCode(ex.Status,new{detail=ex.Message});}
    }

    private async Task<IActionResult> RegisterCoreAsync(RegisterRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrWhiteSpace(request.Password)) return BadRequest("用户名和密码不能为空");
        if (request.Password != request.ConfirmPassword) return BadRequest("两次密码不一致");
        if (await users.FindByNameAsync(request.UserName.Trim()) is not null) return Conflict("用户名已存在");
        // JwtBearer 默认会把 "sub" 映射成 ClaimTypes.NameIdentifier，必须两种都查，
        // 否则游客会话永远找不到当前用户，注册会新建账号而不是升级游客身份。
        var subject = User.FindFirst("sub")?.Value
            ?? User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var machineId = Request.Headers["X-Machine-Id"].FirstOrDefault() ?? User.FindFirst("machine_id")?.Value;
        var existing = string.IsNullOrWhiteSpace(subject) ? null : await users.FindByIdAsync(subject);
        // A device id is not proof of account ownership. Only an authenticated guest can be upgraded.
        if (existing is not null && (User.HasClaim("guest", "true") || existing.GuestExpiresAt != null))
        {
            existing.MachineId = machineId ?? existing.MachineId;
            existing.RegisteredAt = DateTime.UtcNow;
            existing.UserName = request.UserName.Trim(); existing.NormalizedUserName = request.UserName.Trim().ToUpperInvariant(); existing.Name = request.UserName.Trim(); existing.LastActivityAt = DateTime.UtcNow; existing.GuestExpiresAt = null; existing.LastUsernameChangedAt = DateTime.UtcNow;
            ApplyRegistrationContacts(existing,request);
            var update = await users.UpdateAsync(existing);
            if (!update.Succeeded) return BadRequest(update.Errors.Select(x => x.Description));
            db.UsernameHistories.Add(new UsernameHistory { UserId = existing.Id, UserName = existing.UserName, ChangedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            await users.RemoveFromRoleAsync(existing, "Guests");
            await users.AddToRoleAsync(existing, "Registered");
            var password = await users.AddPasswordAsync(existing, request.Password);
            if (!password.Succeeded) return BadRequest(password.Errors.Select(x => x.Description));
            await new AccountIdentityDirectory(db,users).EnsureAsync(existing);
            return Ok(new { userId = existing.Id, message = "注册成功，已保留游客购物车和客户身份" });
        }
        var user = new ApplicationUser { UserName = request.UserName.Trim(), Name = request.UserName.Trim(), LastName = "", CardNumber = "NOT_CONFIGURED", SecurityNumber = "000", Expiration = "12/99", CardHolderName = request.UserName.Trim(), MachineId = Request.Headers["X-Machine-Id"].FirstOrDefault() ?? User.FindFirst("machine_id")?.Value, LastActivityAt = DateTime.UtcNow, RegisteredAt = DateTime.UtcNow, LastUsernameChangedAt = DateTime.UtcNow };
        ApplyRegistrationContacts(user,request);
        var result = await users.CreateAsync(user, request.Password);
        if (!result.Succeeded) return BadRequest(result.Errors.Select(x => x.Description));
        await users.AddToRoleAsync(user, "Registered");
        await new AccountIdentityDirectory(db,users).EnsureAsync(user);
        return Ok(new { userId = user.Id, message = "注册成功" });
    }
    private static void ApplyRegistrationContacts(ApplicationUser user,RegisterRequest request)
    {
        user.Email=string.IsNullOrWhiteSpace(request.Email)?"":request.Email.Trim();
        user.PhoneNumber=string.IsNullOrWhiteSpace(request.PhoneNumber)?"":ContactVerificationService.Normalize("sms",request.PhoneNumber);
        user.EmailConfirmed=!string.IsNullOrWhiteSpace(request.Email);
        user.PhoneNumberConfirmed=!string.IsNullOrWhiteSpace(request.PhoneNumber);
    }
}

public sealed record RegisterRequest(string UserName, string Password, string ConfirmPassword,
    [EmailAddress,MaxLength(254)]string Email=null,[MaxLength(30)]string PhoneNumber=null,
    [MaxLength(128)]string EmailVerificationToken=null,[MaxLength(128)]string PhoneVerificationToken=null);
public sealed record UpdateUsernameRequest(string UserName);
public sealed record UpdateProfileRequest(string Nickname, string Email, string PhoneNumber);

public sealed class WebRegistrationInput
{
    public string UserName { get; set; }
    public string Password { get; set; }
    public string ConfirmPassword { get; set; }
    public string ReturnUrl { get; set; }
}

