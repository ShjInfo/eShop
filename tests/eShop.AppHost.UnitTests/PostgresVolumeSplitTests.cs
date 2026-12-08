using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using eShop.AppHost;
using Microsoft.Extensions.Configuration;

namespace eShop.AppHost.UnitTests;

/// <summary>
/// 同机拆卷回归（WK-20261208-08）：仓库编排默认使用开发独立卷，
/// 绝不默认指向生产卷 eshop-postgres-data；生产经显式配置钉住原卷。
/// </summary>
[TestClass]
public class PostgresVolumeSplitTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void UnconfiguredVolumeUsesDevelopmentVolumeNotProduction(string? configured)
    {
        var configuration = BuildConfiguration(configured);

        var resolved = Extensions.ResolvePostgresDataVolume(configuration);

        Assert.AreEqual("eshop-dev-postgres-data", resolved);
        Assert.AreNotEqual("eshop-postgres-data", resolved);
    }

    [TestMethod]
    public void ExplicitConfigurationPinsProductionVolume()
    {
        var configuration = BuildConfiguration("eshop-postgres-data");

        Assert.AreEqual("eshop-postgres-data", Extensions.ResolvePostgresDataVolume(configuration));
    }

    [TestMethod]
    public void ExplicitConfigurationCanPinAnyExistingVolume()
    {
        var configuration = BuildConfiguration("eshop-custom-existing-data");

        Assert.AreEqual("eshop-custom-existing-data", Extensions.ResolvePostgresDataVolume(configuration));
    }

    [TestMethod]
    public void DevelopmentAndProductionVolumeConstantsDiffer()
    {
        // 经方法返回值断言，避免对编译期常量做恒真比较（MSTEST0032）。
        var production = Extensions.ResolvePostgresDataVolume(BuildConfiguration("eshop-postgres-data"));
        var development = Extensions.ResolvePostgresDataVolume(BuildConfiguration(null));
        Assert.AreNotEqual(production, development);
        Assert.AreEqual("eshop-postgres-data", production);
        Assert.AreEqual("eshop-dev-postgres-data", development);
    }

    [TestMethod]
    public void PostgresResourceMountsResolvedDevelopmentVolumeByDefault()
    {
        var builder = CreateBuilder();
        var password = builder.AddParameter("postgres-password", () => "unit-test-only", secret: true);
        var volume = Extensions.ResolvePostgresDataVolume(builder.Configuration);
        var postgres = builder.AddPostgres("postgres", password: password)
            .WithDataVolume(volume);

        Assert.IsTrue(postgres.Resource.TryGetContainerMounts(out var mounts));
        // 挂载目标随镜像版本变化（≤17 为 /var/lib/postgresql/data，≥18 为 /var/lib/postgresql），
        // 拆卷断言只关心命名卷来源，不绑定具体目标路径。
        var volumeMounts = mounts.Where(m => m.Type == ContainerMountType.Volume).ToArray();
        Assert.HasCount(1, volumeMounts);
        Assert.AreEqual("eshop-dev-postgres-data", volumeMounts[0].Source);
        Assert.AreNotEqual("eshop-postgres-data", volumeMounts[0].Source);
    }

    private static IConfiguration BuildConfiguration(string? volume) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Postgres:DataVolume"] = volume })
            .Build();

    private static IDistributedApplicationBuilder CreateBuilder() =>
        DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            AssemblyName = typeof(PostgresVolumeSplitTests).Assembly.FullName,
            DisableDashboard = true
        });
}