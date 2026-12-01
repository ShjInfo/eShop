namespace eShop.Identity.API.Controllers;

[ApiController, Authorize, Route("api/identity/account/ledger-sync")]
public sealed class PersonalLedgerRelayController(LedgerRelayHub relay, AccountSessionAuthority authority) : ControllerBase
{
    [HttpGet]
    public async Task Connect(string room, string device, CancellationToken ct)
    {
        var subject = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject) || User.IsInRole("Guests")) { Response.StatusCode = 403; return; }
        if (room is null || room.Length != 64 || !room.All(Uri.IsHexDigit) || !Guid.TryParseExact(device, "N", out _) || !HttpContext.WebSockets.IsWebSocketRequest)
        { Response.StatusCode = 400; return; }
        Response.Headers.CacheControl = "no-store";
        using var socket = await HttpContext.WebSockets.AcceptWebSocketAsync();
        await relay.RunAsync(subject, room.ToUpperInvariant(), device.ToLowerInvariant(), socket, async token =>
        {
            if (long.TryParse(User.FindFirst("exp")?.Value, out var expiry) && DateTimeOffset.FromUnixTimeSeconds(expiry) <= DateTimeOffset.UtcNow) return false;
            var current = await authority.ProjectAsync(User, token);
            return current is not null && !current.IsInRole("Guests");
        }, ct);
    }
}
