using Dapper;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    public async Task<OwnedResource> GetApplicationOwnershipAsync(Guid id,CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        var subject=await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT ApplicantSubject FROM dbo.ShopApplication WHERE Id=@id;",new{id},cancellationToken:ct));
        return new(ApplicantSubject:subject,Active:!string.IsNullOrEmpty(subject));
    }
}

public static class ApplicationOwnership
{
    public static async Task<bool> HasApplicantAccessAsync(HttpContext context)
        => (await context.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User,null,"ShopApplicant")).Succeeded;
    public static async Task<bool> CheckAsync(HttpContext context,PlatformAdminRepository repository,Guid id,CancellationToken ct)
        => (await context.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User,
            await repository.GetApplicationOwnershipAsync(id,ct),OwnershipRequirement.ApplicationOwner)).Succeeded;
}
