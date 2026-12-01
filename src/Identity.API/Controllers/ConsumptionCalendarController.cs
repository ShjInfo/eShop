using System.Text.Json;
using eShop.ConsumptionCalendar;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.Identity.API.Controllers;

[ApiController]
[Authorize(AuthenticationSchemes = "Bearer")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/identity/account/consumption-calendar")]
public sealed class ConsumptionCalendarController(ApplicationDbContext db, IDataProtectionProvider protection, TimeProvider time) : ControllerBase
{
    private string Subject => User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private bool CanSync => !string.IsNullOrWhiteSpace(Subject) && !User.IsInRole("Guests");
    private IDataProtector Protector => protection.CreateProtector("ConsumptionCalendar.v1", Subject);

    [HttpGet("plan")]
    public async Task<ActionResult<ConsumptionPlan>> ReadPlan(CancellationToken ct)
    {
        if (!CanSync) return Forbid();
        var month = ConsumptionPlan.NextMonth(time.GetUtcNow());
        var payload = await db.Database.SqlQuery<string>($"""
            SELECT "Payload" AS "Value" FROM "ConsumptionPlans"
            WHERE "UserId" = {Subject} AND "Month" = {month}
            """).SingleOrDefaultAsync(ct);
        return new ConsumptionPlan(month, payload is null ? null : JsonSerializer.Deserialize<decimal>(
            protection.CreateProtector("ConsumptionPlan.v1", Subject).Unprotect(payload)));
    }

    [HttpPut("plan")]
    public async Task<ActionResult<ConsumptionPlan>> SavePlan(ConsumptionPlan plan, CancellationToken ct)
    {
        if (!CanSync) return Forbid();
        if (plan.Month != ConsumptionPlan.NextMonth(time.GetUtcNow())) return Conflict();
        if (plan.Amount is not { } amount || amount < 0 || amount > 1_000_000_000m || decimal.Round(amount, 2) != amount)
            return BadRequest();
        var payload = protection.CreateProtector("ConsumptionPlan.v1", Subject).Protect(JsonSerializer.Serialize(amount));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ConsumptionPlans" ("UserId", "Month", "Payload") VALUES ({Subject}, {plan.Month}, {payload})
            ON CONFLICT ("UserId", "Month") DO UPDATE SET "Payload" = EXCLUDED."Payload"
            """, ct);
        return plan;
    }

    [HttpGet("status")]
    public async Task<ActionResult<CalendarSyncState>> Status(CancellationToken ct)
    {
        if (!CanSync) return Forbid();
        var status = await db.Database.SqlQuery<SnapshotStatus>($"""
            SELECT "Version", "PublishedAt" FROM "ConsumptionCalendarSnapshots" WHERE "UserId" = {Subject}
            """).SingleOrDefaultAsync(ct);
        return new CalendarSyncState(status?.Version, status?.PublishedAt);
    }

    [HttpGet]
    public async Task<ActionResult<CalendarMonth>> Read(DateOnly month, CancellationToken ct)
    {
        if (!CanSync) return Forbid();
        if (month == default || month.Day != 1) return BadRequest();
        var snapshot = await db.Database.SqlQuery<Snapshot>($"""
            SELECT "Version", "PublishedAt", "Payload" FROM "ConsumptionCalendarSnapshots" WHERE "UserId" = {Subject}
            """).SingleOrDefaultAsync(ct);
        if (snapshot is null) return new CalendarMonth(new(null, null), []);
        var entries = JsonSerializer.Deserialize<CalendarEntry[]>(Protector.Unprotect(snapshot.Payload)) ?? [];
        return new CalendarMonth(new(snapshot.Version, snapshot.PublishedAt),
            entries.Where(entry => entry.Date.Year == month.Year && entry.Date.Month == month.Month).ToArray());
    }

    [HttpPut]
    [RequestSizeLimit(4 * 1024 * 1024)]
    public async Task<ActionResult<CalendarSyncState>> Publish(CalendarUpload upload, CancellationToken ct)
    {
        if (!CanSync) return Forbid();
        if ((upload.ExpectedVersion is not null && !Guid.TryParseExact(upload.ExpectedVersion, "N", out _)) ||
            upload.Entries is null || upload.Entries.Length > 20_000 ||
            upload.Entries.Any(entry => entry is null || entry.Date == default || entry.Amount <= 0 ||
                entry.Amount > 1_000_000_000_000m || decimal.Round(entry.Amount, 2) != entry.Amount ||
                entry.Currency is not { Length: 3 } || !entry.Currency.All(char.IsAsciiLetterUpper) ||
                string.IsNullOrWhiteSpace(entry.Category) || entry.Category.Length > 50))
            return BadRequest();

        var version = Guid.NewGuid().ToString("N");
        var publishedAt = time.GetUtcNow();
        var payload = Protector.Protect(JsonSerializer.Serialize(upload.Entries));
        var changed = upload.ExpectedVersion is null
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "ConsumptionCalendarSnapshots" ("UserId", "Version", "PublishedAt", "Payload")
                VALUES ({Subject}, {version}, {publishedAt}, {payload}) ON CONFLICT ("UserId") DO NOTHING
                """, ct)
            : await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "ConsumptionCalendarSnapshots" SET "Version" = {version}, "PublishedAt" = {publishedAt}, "Payload" = {payload}
                WHERE "UserId" = {Subject} AND "Version" = {upload.ExpectedVersion}
                """, ct);
        if (changed == 0) return Conflict();
        return new CalendarSyncState(version, publishedAt);
    }

    [HttpDelete]
    public async Task<IActionResult> Revoke(CancellationToken ct)
    {
        if (!CanSync) return Forbid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "ConsumptionCalendarSnapshots" WHERE "UserId" = {Subject}
            """, ct);
        return NoContent();
    }

    private sealed record SnapshotStatus(string Version, DateTimeOffset PublishedAt);
    private sealed record Snapshot(string Version, DateTimeOffset PublishedAt, string Payload);
}
