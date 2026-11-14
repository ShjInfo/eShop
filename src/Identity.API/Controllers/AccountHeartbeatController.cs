using eShop.Identity.API.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
public sealed class AccountHeartbeatController(ApplicationDbContext db) : ControllerBase
{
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
            if(request.ErrorReport.Length>2_000_000)return BadRequest(new{detail="错误报告过大，请分批上报。"});
            List<ClientErrorReport> reports=null;
            try{reports=System.Text.Json.JsonSerializer.Deserialize<List<ClientErrorReport>>(request.ErrorReport);}
            catch(System.Text.Json.JsonException){}
            if(reports?.Count>5)return BadRequest(new{detail="每批最多上报 5 条错误。"});
            if(reports is null||reports.Count==0)reports=[new(DateTimeOffset.UtcNow,null,null,request.ErrorReport)];
            foreach(var report in reports)
            {
                if(report is null)continue;
                db.SystemLogs.Add(new eShop.Identity.API.Models.SystemLog
                {
                    LogLevelId = 40,
                    ShortMessage = string.IsNullOrWhiteSpace(report.Source)?"Client heartbeat error report"
                        :eShop.ServiceDefaults.LogPrivacy.Limit(eShop.ServiceDefaults.LogPrivacy.Redact($"[ClientApp] {report.Source}: {report.Message}"),4000),
                    FullMessage = eShop.ServiceDefaults.LogPrivacy.Limit(eShop.ServiceDefaults.LogPrivacy.Redact(report.Details??report.Message??""),128000),
                    PersonId = subject,
                    IpAddress=HttpContext.Connection.RemoteIpAddress?.ToString(),PageUrl="ClientApp",
                    CreatedOnUtc = report.Time==default||report.Time>DateTimeOffset.UtcNow.AddMinutes(5)?now:report.Time.UtcDateTime
                });
            }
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
public sealed record ClientErrorReport(DateTimeOffset Time,string Source,string Message,string Details);
