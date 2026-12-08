using System.Text.RegularExpressions;

namespace eShop.AppHost.UnitTests;

/// <summary>
/// CI 产物 digest 一致性回归（WK-20261208-13，评审稿 P0-4/P1-2/P2-1）：
/// 发布工作流的可执行工程矩阵必须覆盖编排器注册的全部组件；预发布编排、启动脚本与
/// 晋级校验脚本的应用集合必须一一对应，杜绝「tag 固定旧镜像、内容无强绑定」回归。
/// </summary>
[TestClass]
public class ReleaseArtifactConsistencyTests
{
    private static string RepoRoot => FindRepositoryRoot();

    [TestMethod]
    public void ReleaseWorkflowPublishesEveryOrchestratedProject()
    {
        var workflow = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "release-artifact.yml"));
        var published = Regex.Matches(workflow, "\"[a-z-]+:(src/[A-Za-z.]+|tools/[A-Za-z.]+)/[A-Za-z.]+\\.csproj\"")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 编排器注册的全部工程组件（AppHost.cs / Admin.AppHost AppHost.cs 的 AddDotnetProject）。
        var orchestrated = new[]
        {
            "src/Identity.API", "src/Basket.API", "src/Catalog.API", "src/Shop.API",
            "src/PlatformAdmin.API", "src/ShopAdmin.API", "src/Ordering.API", "src/OrderProcessor",
            "src/PaymentProcessor", "src/Webhooks.API", "src/PlatformGateway", "src/WebhookClient", "src/WebApp"
        };
        foreach (var project in orchestrated)
        {
            Assert.Contains(project, published);
        }

        // 店铺宿主与编排器自身、测试支付工具也必须有产物。
        foreach (var extra in new[] { "src/ShopHost.Agent", "src/ShopHost.Runtime", "src/eShop.AppHost", "src/Admin.AppHost", "tools/MockPay" })
        {
            Assert.Contains(extra, published);
        }

        // 矩阵中每个工程文件必须真实存在（防改名后工作流静默失效）。
        foreach (Match match in Regex.Matches(workflow, "\"[a-z-]+:((?:src|tools)/[A-Za-z.]+/[A-Za-z.]+\\.csproj)\""))
        {
            var relative = match.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar);
            Assert.IsTrue(File.Exists(Path.Combine(RepoRoot, relative)), $"工作流引用的工程不存在：{relative}");
        }
    }

    [TestMethod]
    public void WorkflowRecordsPerFileAndPackageDigests()
    {
        var workflow = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "release-artifact.yml"));
        // 逐文件清单＋包哈希＋摘要留痕＋artifact 上传，四者缺一不可。
        Assert.Contains("SHA256SUMS.txt", workflow);
        Assert.Contains("sha256sum \"eshop-server-", workflow);
        Assert.Contains("GITHUB_STEP_SUMMARY", workflow);
        Assert.Contains("actions/upload-artifact@v4", workflow);
        // 清单不得自哈希（生成时排除自身）。
        Assert.Contains("! -name SHA256SUMS.txt", workflow);
    }

    [TestMethod]
    public void PreprodComposeHasNoFrozenApplicationTags()
    {
        var compose = File.ReadAllText(Path.Combine(RepoRoot, "deploy", "preprod", "compose.yml"));
        // 全部 eshop-wk19-* 应用镜像必须随 RELEASE 变量；基础设施镜像（nginx/pgvector/rabbitmq/redis）不在断言范围。
        var appImages = Regex.Matches(compose, @"image:\s*(eshop-wk19-[a-z-]+):(\S+)")
            .Select(m => (Name: m.Groups[1].Value, Tag: m.Groups[2].Value))
            .ToArray();
        Assert.IsGreaterThanOrEqualTo(9, appImages.Length, "预发布应用镜像数量应不少于 9 个");
        foreach (var (name, tag) in appImages)
        {
            Assert.AreEqual("${RELEASE:?}", tag, $"{name} 仍固定旧标签，tag 与内容无强绑定：{tag}");
        }
        Assert.DoesNotContain("rc-android", compose);
    }

    [TestMethod]
    public void PreprodStartScriptAndSyncToolCoverSameApplications()
    {
        var startScript = File.ReadAllText(Path.Combine(RepoRoot, "deploy", "preprod", "start.sh"));
        var loop = Regex.Match(startScript, @"for app in ([a-z ]+); do");
        Assert.IsTrue(loop.Success, "start.sh 应保留应用构建循环");
        var startApps = loop.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

        var syncTool = File.ReadAllText(Path.Combine(RepoRoot, "deploy", "preprod", "sync-release.py"));
        var appsLine = Regex.Match(syncTool, @"APPS = \(([^)]+)\)");
        Assert.IsTrue(appsLine.Success, "sync-release.py 应声明 APPS 集合");
        var syncApps = Regex.Matches(appsLine.Groups[1].Value, "\"([a-z-]+)\"")
            .Select(m => m.Groups[1].Value).ToHashSet();

        Assert.IsTrue(startApps.SetEquals(syncApps),
            $"start.sh 构建集合与 sync-release.py 核验集合不一致：start=[{string.Join(",", startApps.OrderBy(x => x))}] sync=[{string.Join(",", syncApps.OrderBy(x => x))}]");

        // 编排中的应用服务（eshop-wk19-*）必须全部被两集合覆盖。
        var compose = File.ReadAllText(Path.Combine(RepoRoot, "deploy", "preprod", "compose.yml"));
        var composeApps = Regex.Matches(compose, @"image:\s*eshop-wk19-([a-z-]+):")
            .Select(m => m.Groups[1].Value).ToHashSet();
        Assert.IsTrue(composeApps.SetEquals(startApps), "compose 应用服务与 start.sh 构建集合不一致");
    }

    [TestMethod]
    public void ReleaseInfoManifestCoversAllServiceDlls()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot, "deploy", "release-info.ps1"));
        // 版本清单必须同时保留 AppHost 哈希（兼容旧消费）与全服务 DLL 哈希表。
        Assert.Contains("appHostDllSha256", script);
        Assert.Contains("serviceDllSha256", script);
        Assert.Contains("Get-FileHash", script);
    }

    [TestMethod]
    public void VerifyArtifactScriptChecksPackageAndPerFileHashes()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot, "deploy", "verify-release-artifact.ps1"));
        Assert.Contains("Get-FileHash", script);
        Assert.Contains("SHA256SUMS.txt", script);
        Assert.Contains("artifact-manifest.json", script);
        // 不覆盖既有解包目录（N-1 回退保留）。
        Assert.Contains("不覆盖既有目录", script);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "eShop.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate the eShop repository root.");
    }
}
