using Duende.IdentityServer.Events;

namespace eShop.Identity.API.Services;

public sealed class DatabaseIdentityEventSink(IServiceScopeFactory scopes) : IEventSink
{
    public async Task PersistAsync(Event evt)
    {
        // Use a separate scope so protocol audit never flushes a caller's pending business changes.
        await using var scope=scopes.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AccountSecurityEvents.Add(new(){Kind="identity_protocol_event",
            Allowed=evt is TokenIntrospectionSuccessEvent check?check.IsActive:evt.EventType is EventTypes.Success or EventTypes.Information,
            Details=$"{evt.Category}/{evt.Name}; event={evt.Id}"});
        // Do not serialize the event: some Duende event types contain raw tokens.
        await db.SaveChangesAsync();
    }
}
