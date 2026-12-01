using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace eShop.Identity.API.Services;

public static class ContactRecoveryExtensions
{
    public static IServiceCollection AddContactRecovery(this IServiceCollection services,int requestsPerMinute=10)
    {
        services.AddScoped<IContactCodeDelivery,ContactCodeDelivery>();
        services.AddScoped<ContactVerificationService>();
        services.AddSingleton<ContactCodeDeliveryQueue>();
        services.AddHostedService<ContactCodeDeliveryWorker>();
        // Deliver one code once. A timeout must not automatically send duplicate messages.
#pragma warning disable EXTEXP0001
        services.AddHttpClient("ContactCodeDelivery",client=>client.Timeout=TimeSpan.FromSeconds(15)).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        services.AddRateLimiter(options=>
        {
            options.RejectionStatusCode=429;
            options.AddPolicy("ContactDiscovery",context=>RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirst("sub")?.Value??context.Connection.RemoteIpAddress?.ToString()??"unknown",_=>new FixedWindowRateLimiterOptions
                {PermitLimit=30,Window=TimeSpan.FromMinutes(1),QueueLimit=0}));
            options.AddPolicy("ContactRecovery",context=>RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString()??"unknown",_=>new FixedWindowRateLimiterOptions
                {PermitLimit=requestsPerMinute,Window=TimeSpan.FromMinutes(1),QueueLimit=0}));
        });
        return services;
    }
}
