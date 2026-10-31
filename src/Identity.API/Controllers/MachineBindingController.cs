using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/account")]
public sealed class MachineBindingController(ApplicationDbContext db, ILogger<MachineBindingController> logger, IConfiguration configuration, eShop.Identity.API.Services.AccessTokenValidator tokenValidator) : ControllerBase
{
    [HttpPost("machine-binding")]
    [AllowAnonymous]
    public async Task<IActionResult> Bind([FromBody] MachineBindingRequest request, CancellationToken ct)
    {
        var bearer = Request.Headers.Authorization.ToString();
        if (!bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Unauthorized();
        var token = bearer[7..].Trim();
        var principal = await tokenValidator.ValidateAsync(token, ct);
        if (principal is null) return Unauthorized();
        var subject = principal.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(request.MachineId)) return Unauthorized();
        var tokenMachineId = principal.FindFirst("machine_id")?.Value;
        if (!string.IsNullOrWhiteSpace(tokenMachineId) && !string.Equals(tokenMachineId, request.MachineId.Trim(), StringComparison.Ordinal))
            return Unauthorized();
        var now = DateTime.UtcNow;
        var windowHours = Math.Max(1, configuration.GetValue<int?>("Security:MachineIdChangeWindowHours") ?? 24);
        var threshold = Math.Max(1, configuration.GetValue<int?>("Security:MachineIdChangeWarningThreshold") ?? 20);
        var recent = await db.ClientLogs.Where(x => x.PersonId == subject && (x.ShortMessage == "Machine binding" || x.ShortMessage == "MachineId changed") && x.CreatedOnUtc >= now.AddHours(-windowHours)).OrderByDescending(x => x.CreatedOnUtc).ToListAsync(ct);
        var previous = recent.FirstOrDefault()?.FullMessage?.Replace("machine_id=", "", StringComparison.OrdinalIgnoreCase);
        var changed = !string.IsNullOrWhiteSpace(previous) && !string.Equals(previous, request.MachineId.Trim(), StringComparison.Ordinal);
        db.ClientLogs.Add(new ClientLog { PersonId = subject, LogLevelId = changed ? 30 : 20, ShortMessage = changed ? "MachineId changed" : "Machine binding", FullMessage = request.MachineId.Trim(), CreatedOnUtc = now });
        if (changed) logger.LogWarning("MachineId changed for {Subject}: {Previous} -> {Current}", subject, previous, request.MachineId);
        var decision = MachineBindingPolicy.Evaluate(recent.Select(x => x.FullMessage), request.MachineId.Trim(), threshold);
        await db.SaveChangesAsync(ct);
        return Ok(new { machineId = request.MachineId.Trim(), changed, warning = decision.Warning, distinctMachineCount = decision.DistinctMachineCount, threshold = decision.Threshold, windowHours });
    }
}

public sealed record MachineBindingRequest(string MachineId);
