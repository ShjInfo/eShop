using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/test")]
public sealed class DevelopmentIdentityTestController(
    IWebHostEnvironment environment,
    UserManager<ApplicationUser> users,
    ApplicationDbContext db) : ControllerBase
{
    [HttpPost("reset-users")]
    public async Task<IActionResult> ResetUsers()
    {
        if (!environment.IsDevelopment()) return NotFound();
        foreach (var (email, userName) in new[] { ("AliceSmith@email.com", "alice"), ("BobSmith@email.com", "bob") })
        {
            var user = await db.Users.FirstOrDefaultAsync(x => x.Email == email);
            if (user is null) continue;
            var conflicts = await db.Users.Where(x => x.UserName == userName && x.Id != user.Id).ToListAsync();
            foreach (var conflict in conflicts) await users.DeleteAsync(conflict);
            user.UserName = userName;
            user.NormalizedUserName = userName.ToUpperInvariant();
            user.LastUsernameChangedAt = null;
            var update = await users.UpdateAsync(user);
            if (!update.Succeeded) return BadRequest(update.Errors.Select(x => x.Description));
            var token = await users.GeneratePasswordResetTokenAsync(user);
            var password = await users.ResetPasswordAsync(user, token, "Pass123$");
            if (!password.Succeeded) return BadRequest(password.Errors.Select(x => x.Description));
            db.UsernameHistories.RemoveRange(db.UsernameHistories.Where(x => x.UserId == user.Id));
        }
        await db.SaveChangesAsync();
        return Ok(new { message = "Development test users reset", users = new[] { "alice", "bob" } });
    }
}
