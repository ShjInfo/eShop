using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace eShop.Identity.API.Services;

public sealed class ContactDiscoveryReadiness(ContactDiscoveryRuntime runtime) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,CancellationToken cancellationToken=default) =>
        await runtime.ProbeAsync().WaitAsync(cancellationToken)
            ? HealthCheckResult.Healthy("Contact discovery artifact and Node runtime verified.")
            : HealthCheckResult.Degraded("Contact discovery unavailable; use invitation links or contact cards.");
}
