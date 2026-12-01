using eShop.Chat;
namespace eShop.PlatformAdmin.API;

public static class ContactInvitationEndpoints
{
    public static void MapContactInvitations(this WebApplication app)
    {
        var group=app.MapGroup("/api/public/contact-invites").AllowAnonymous().RequireRateLimiting("public-nearby");
        group.AddEndpointFilter(async(c,next)=>{Headers(c.HttpContext);return await next(c);});
        group.MapGet("/{id:guid}",async(Guid id,PlatformAdminRepository repo,CancellationToken ct)=>
            await repo.PublicContactInvitationAsync(id,ct) is {} card?Results.Ok(card):Results.NotFound());
        group.MapGet("/{id:guid}/page",async(Guid id,HttpContext http,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            var card=await repo.PublicContactInvitationAsync(id,ct);
            var config=http.RequestServices.GetRequiredService<IConfiguration>();
            var origin=config["ContactInvites:PublicBaseUrl"];if(string.IsNullOrWhiteSpace(origin))origin=config["SelfHosting:PublicUrl"];
            var code="jsh-contact:"+id.ToString("D");var link=string.IsNullOrWhiteSpace(origin)?code:ContactInvitations.Link(origin,id,true);
            // The platform API has no browser login session. Continue in the native client;
            // a separately deployed WebApp can supply its public invitation landing address.
            var web=config["ContactInvites:WebAppUrl"];
            var apply=string.IsNullOrWhiteSpace(web)?null:ContactInvitations.Link(web,id);
            return Results.Content(ContactInvitationPage.Render(card,code,link,apply),"text/html; charset=utf-8",statusCode:card is null?404:200);
        });
    }
    public static void Headers(HttpContext http)
    {
        http.Response.Headers.CacheControl="no-store";http.Response.Headers["Referrer-Policy"]="no-referrer";
        http.Response.Headers["X-Robots-Tag"]="noindex, nofollow, noarchive";http.Response.Headers["X-Content-Type-Options"]="nosniff";
        http.Response.Headers.ContentSecurityPolicy=ContactInvitationPage.ContentSecurityPolicy;
    }
}
