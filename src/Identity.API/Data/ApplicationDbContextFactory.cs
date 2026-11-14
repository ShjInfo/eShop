using Microsoft.EntityFrameworkCore.Design;

namespace eShop.Identity.API.Data;

public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(
            config.GetConnectionString("identitydb") ?? "Host=localhost;Database=identitydb;Username=postgres");
        return new ApplicationDbContext(options.Options);
    }
}
