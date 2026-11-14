using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.EntityFrameworkCore.Design;

namespace eShop.Identity.API.Data;

public sealed class OperationalDbContext(DbContextOptions<OperationalDbContext> options)
    : PersistedGrantDbContext<OperationalDbContext>(options);

public sealed class OperationalDbContextFactory : IDesignTimeDbContextFactory<OperationalDbContext>
{
    public OperationalDbContext CreateDbContext(string[] args)
    {
        var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        return new(new DbContextOptionsBuilder<OperationalDbContext>()
            .UseApplicationServiceProvider(new ServiceCollection().AddSingleton(new Duende.IdentityServer.EntityFramework.Options.OperationalStoreOptions()).BuildServiceProvider())
            .UseNpgsql(
            config.GetConnectionString("identitydb") ?? "Host=localhost;Database=identitydb;Username=postgres",
            o => o.MigrationsHistoryTable("__OperationalMigrationsHistory")).Options);
    }
}
