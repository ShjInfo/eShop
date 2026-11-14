namespace eShop.Identity.API.Controllers;

[ApiController]
[Route("api/identity/admin/sessions")]
[Authorize(Policy="PlatformAdmin")]
public sealed class AccountSessionAdministrationController(ISessionManagementService management,PersistentAccountSessions sessions) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery]string subjectId,[FromQuery]int take=50,CancellationToken ct=default)
    {
        Response.Headers.CacheControl="no-store";
        var result=await management.QuerySessionsAsync(new Duende.IdentityServer.Stores.SessionQuery{SubjectId=subjectId,CountRequested=Math.Clamp(take,1,100)},ct);
        return Ok(result.Results.Select(s=>new{s.SubjectId,s.SessionId,s.Created,s.Renewed,s.Expires,s.ClientIds}));
    }

    [HttpPost("revoke")]
    public async Task<IActionResult> Revoke(RevokeAccountSessionsRequest request,CancellationToken ct)
    {
        Response.Headers.CacheControl="no-store";
        await sessions.RevokeProtocolAsync(request.SubjectId,request.SessionId,"administrator_revoked",ct);
        return Ok();
    }
}

public sealed record RevokeAccountSessionsRequest([Required,MaxLength(200)]string SubjectId,[MaxLength(100)]string SessionId);
