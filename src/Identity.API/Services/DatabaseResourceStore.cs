namespace eShop.Identity.API.Services;

// Protocol resource definitions are fixed; credentials and account grants are read from the database.
public sealed class DatabaseResourceStore(ApplicationDbContext db) : IResourceStore
{
    private readonly InMemoryResourcesStore inner = new(Config.GetResources(), Config.GetApis(), Config.GetApiScopes());
    public Task<IEnumerable<IdentityResource>> FindIdentityResourcesByScopeNameAsync(IEnumerable<string> scopes) => inner.FindIdentityResourcesByScopeNameAsync(scopes);
    public Task<IEnumerable<ApiScope>> FindApiScopesByNameAsync(IEnumerable<string> scopes) => inner.FindApiScopesByNameAsync(scopes);
    public Task<IEnumerable<ApiResource>> FindApiResourcesByScopeNameAsync(IEnumerable<string> scopes) => inner.FindApiResourcesByScopeNameAsync(scopes);
    public Task<Resources> GetAllResourcesAsync() => inner.GetAllResourcesAsync();
    public async Task<IEnumerable<ApiResource>> FindApiResourcesByNameAsync(IEnumerable<string> names)
    {
        var requested = names.ToArray();
        var resources = (await inner.FindApiResourcesByNameAsync(requested)).ToList();
        if (requested.Contains("account-validation"))
        {
            var credential = await db.ApiValidationCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.Name == "account-validation" && x.Active);
            if (credential is not null) resources.Add(new ApiResource("account-validation")
            {
                Scopes = DatabaseAccountPermissions.KnownScopes.ToList(),
                // The introspection answer is shaped by the calling resource's claim
                // surface; without these the caller loses role and person identity.
                UserClaims = { "role", "global_person_id" },
                ApiSecrets = { new Secret(credential.SecretHash) }
            });
        }
        return resources;
    }
}
