using eShop.Identity.API.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
public sealed class AccountHeartbeatController(ApplicationDbContext db) : ControllerBase
{
    private readonly ILogger<AccountHeartbeatController> _logger;
    public AccountHeartbeatController(ApplicationDbContext db, ILogger<AccountHeartbeatController> logger) : this(db) => _logger = logger;
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromMinutes(5);
    [HttpPost("heartbeat")]
    [Authorize]
    public async Task<IActionResult> Heartbeat([FromBody] HeartbeatRequest request, CancellationToken cancellationToken)
    {
        var subject = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject)) return Unauthorized();
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == subject, cancellationToken);
        if (user is null) return Unauthorized();

        var now = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request?.ErrorReport))
        {
            _logger.LogWarning("Client error report from {Subject}: {ErrorReport}", subject, request.ErrorReport);
            db.ClientLogs.Add(new eShop.Identity.API.Models.ClientLog
            {
                LogLevelId = 40,
                ShortMessage = "Client heartbeat error report",
                FullMessage = request.ErrorReport,
                PersonId = subject,
                CreatedOnUtc = now
            });
        }
        if (user.FirstActivedTime is null)
        {
            user.FirstActivedTime = now;
        }
        else
        {
            // 心跳间隔只计入合理的在线窗口，避免停机/挂起后一次性累计数小时。
            var elapsed = now - user.LastActivityAt;
            if (elapsed > TimeSpan.Zero)
                user.AccTimeSpan += TimeSpan.FromSeconds(Math.Min(elapsed.TotalSeconds, 5 * 60));
        }
        user.LastActivityAt = now;
        if (User.HasClaim("guest", "true"))
            user.GuestExpiresAt = now.AddDays(3);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new { online = true, firstActivedTime = user.FirstActivedTime, accTimeSpan = user.AccTimeSpan, lastActivityAt = now, guestExpiresAt = user.GuestExpiresAt });
    }

    [HttpGet("online")]
    [Authorize]
    public async Task<IActionResult> Online(CancellationToken cancellationToken)
    {
        var subject = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var user = string.IsNullOrWhiteSpace(subject) ? null : await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == subject, cancellationToken);
        if (user is null) return Unauthorized();
        var online = DateTime.UtcNow - user.LastActivityAt <= HeartbeatTimeout;
        return Ok(new { online, lastActivityAt = user.LastActivityAt });
    }
}

public sealed record HeartbeatRequest(string ErrorReport);
