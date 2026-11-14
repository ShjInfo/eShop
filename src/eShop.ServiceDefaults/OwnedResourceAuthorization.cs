using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ServiceDefaults;

// Construct only from server-side database records, never from a request body.
public sealed record OwnedResource(Guid? OwnerPersonGuid = null, string? ApplicantSubject = null, bool Active = true);

public sealed record OwnershipRequirement(bool Application = false) : IAuthorizationRequirement
{
    public static readonly OwnershipRequirement Shop = new();
    public static readonly OwnershipRequirement ApplicationOwner = new(true);
}

public sealed class OwnedResourceHandler : AuthorizationHandler<OwnershipRequirement, OwnedResource>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnershipRequirement requirement, OwnedResource resource)
    {
        if (context.User.Identity?.IsAuthenticated != true || !resource.Active) return Task.CompletedTask;
        if (requirement.Application)
        {
            var subject = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (context.User.IsInRole("Registered") && !context.User.IsInRole("Guests")
                && context.User.HasClaim("scope", "shops") && !string.IsNullOrEmpty(subject) && subject == resource.ApplicantSubject)
                context.Succeed(requirement);
        }
        else if (AccountPermissions.CanManageShop(context.User)
            && Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var person) && person != Guid.Empty
            && resource.OwnerPersonGuid == person) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

public static class OwnedResourceAuthorization
{
    public static IServiceCollection AddOwnedResourceAuthorization(this IServiceCollection services)
    {
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler, OwnedResourceHandler>();
        return services;
    }
}
