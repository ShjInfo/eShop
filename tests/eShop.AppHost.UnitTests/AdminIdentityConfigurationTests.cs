extern alias AdminHost;
using AdminHost::eShop.Admin.AppHost;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

namespace eShop.AppHost.UnitTests;

[TestClass]
public sealed class AdminIdentityConfigurationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("Identity:IntrospectionSecret")]
    [DataRow("Parameters:identity-introspection-secret")]
    public async Task BothBackendsReceiveTheSharedSecretAndIdentitySettings(string key)
    {
        var builder = CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [key] = "test-only-introspection-secret",
            ["AdminHosting:IdentityUrl"] = "https://identity.example.test"
        });
        var identity = AdminIdentityConfiguration.Create(builder);
        foreach (var (project, audience) in new[] { ("PlatformAdmin.API", "platform-admin"), ("ShopAdmin.API", "shops") })
        {
            var resource = builder.AddDotnetProject(project.ToLowerInvariant().Replace('.', '-'), ProjectPath(project));
            identity.Apply(resource, audience);
            var environment = await EnvironmentAsync(builder, resource);
            Assert.AreEqual("https://identity.example.test", environment["Identity__Url"]);
            Assert.AreEqual(audience, environment["Identity__Audience"]);
            Assert.AreEqual("false", environment["Identity__UseLegacyAccountContext"]);
            var secret = (IValueProvider)environment["Identity__IntrospectionSecret"];
            Assert.AreEqual("test-only-introspection-secret", await secret.GetValueAsync(TestContext.CancellationToken));
        }
        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        Assert.IsTrue(parameter.Secret);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    public void MissingCredentialFailsBeforeBackendsAreStarted(string? secret)
    {
        var builder = CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        { ["Identity:IntrospectionSecret"] = secret });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => AdminIdentityConfiguration.Create(builder));
        Assert.Contains("Identity:IntrospectionSecret", error.Message);
    }

    [TestMethod]
    public async Task ExplicitLegacyContextDoesNotDistributeInternalCredentials()
    {
        var builder = CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        { ["Identity:UseLegacyAccountContext"] = "true", ["Identity:IntrospectionSecret"] = "must-not-be-distributed" });
        var resource = builder.AddDotnetProject("shop-admin-api", ProjectPath("ShopAdmin.API"));
        AdminIdentityConfiguration.Create(builder).Apply(resource, "shops");
        var environment = await EnvironmentAsync(builder, resource);
        Assert.AreEqual("true", environment["Identity__UseLegacyAccountContext"]);
        Assert.IsFalse(environment.ContainsKey("Identity__IntrospectionSecret"));
        Assert.IsFalse(builder.Resources.OfType<ParameterResource>().Any());
    }

    private async Task<IDictionary<string, object>> EnvironmentAsync(IDistributedApplicationBuilder builder, IResourceBuilder<DotnetProjectResource> resource)
    {
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, resource.Resource, cancellationToken: TestContext.CancellationToken);
        foreach (var annotation in resource.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await annotation.Callback(context);
        return context.EnvironmentVariables;
    }

    private static IDistributedApplicationBuilder CreateBuilder() => DistributedApplication.CreateBuilder(new DistributedApplicationOptions
    { AssemblyName = typeof(AdminIdentityConfigurationTests).Assembly.FullName, DisableDashboard = true });

    private static string ProjectPath(string project)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "eShop.slnx"))) root = root.Parent;
        return Path.Combine(root?.FullName ?? throw new DirectoryNotFoundException(), "src", project, project + ".csproj");
    }
}
