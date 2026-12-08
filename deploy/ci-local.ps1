param(
    [switch]$SkipTests,
    [switch]$Full,
    [string]$TestPostgres = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$testTemp = Join-Path $root 'tmp\ci-test-temp'
if (Test-Path -LiteralPath $testTemp) { Remove-Item -LiteralPath $testTemp -Recurse -Force }
New-Item -ItemType Directory -Force -Path $testTemp | Out-Null
$env:TEMP = $testTemp
$env:TMP = $testTemp
$env:TMPDIR = $testTemp
# 开发便利显式开关（WK-20261208-06）：测试宿主需要重置端点与集成测试客户端，显式开启。
$env:ESHOP_ENABLE_DEV_ENDPOINTS = 'true'
Push-Location $root
try {
    # 数据库相关测试只允许连隔离测试库（各测试用 Inconclusive/Skip 守卫，未配置时不会碰运行中的业务库）。
    # -Full 或显式 -TestPostgres 时把连接串分发给各测试项目读取的 ESHOP_TEST_* 变量。
    if ($Full -or -not [string]::IsNullOrWhiteSpace($TestPostgres)) {
        if ([string]::IsNullOrWhiteSpace($TestPostgres)) { $TestPostgres = $env:ESHOP_TEST_PLATFORM_CONNECTION }
        if ([string]::IsNullOrWhiteSpace($TestPostgres)) {
            throw '需要隔离测试库：传 -TestPostgres "Host=...;Port=...;Username=...;Password=...;Database=postgres" 或设 ESHOP_TEST_PLATFORM_CONNECTION'
        }
        $env:ESHOP_TEST_PLATFORM_CONNECTION = $TestPostgres
        $env:ESHOP_TEST_IDENTITY_CONNECTION = $TestPostgres
        $env:ESHOP_TEST_SHOP_CONNECTION = $TestPostgres
        $env:ESHOP_TEST_POS_IDENTITY_CONNECTION = $TestPostgres
        Write-Host "TEST_DB $TestPostgres"
    }

    # eShop.Web.slnf 沿用上游样例范围，不含 Shop.API、PlatformAdmin.API、ShopAdmin.API 与
    # ShopHost.Runtime，这些工程此前从未被门禁编译。eShop.Server.slnf 覆盖全部服务端工程
    # 与测试工程，只排除需要 MAUI 工作负载的 ClientApp、Amap.Maui、HybridApp。
    dotnet build eShop.Server.slnf -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "server build failed: $LASTEXITCODE" }

    if (-not $SkipTests) {
        # 不用 dotnet test：本机 Microsoft.Testing.Platform 的测试宿主在 dotnet test 的
        # 命名管道握手上直接崩溃（0xE0434352），必须直接运行测试宿主（dotnet run 启动 exe）。
        # -Full 的测试工程取自 eShop.Server.slnf 的 tests\* 条目，避免把 Shop.RepairBrowserHost
        # 这类宿主工程或需要 MAUI 工作负载的 ClientApp.UnitTests 误当成测试跑。
        $projects = if ($Full) {
            (Get-Content 'eShop.Server.slnf' -Raw | ConvertFrom-Json).solution.projects |
                Where-Object { $_ -like 'tests\*' } |
                ForEach-Object { ($_ -replace '\\', '/') } |
                Sort-Object
        } else {
            @(
                'tests/PlatformAdmin.UnitTests/PlatformAdmin.UnitTests.csproj',
                'tests/WebApp.UnitTests/WebApp.UnitTests.csproj',
                'tests/PlatformGateway.UnitTests/PlatformGateway.UnitTests.csproj'
            )
        }

        $failed = @()
        foreach ($project in $projects) {
            if (-not (Test-Path -LiteralPath $project)) { throw "missing test project: $project" }
            Write-Host "=== $project"
            if ($Full) {
                # 功能测试项目本身是 Aspire AppHost（Sdk=Aspire.AppHost.Sdk），会按 Debug 产物
                # 启动自身作为 AppHost；不能用 Release 的 --no-build 运行，交给 dotnet run 构建 Debug。
                dotnet run --project $project
            } else {
                dotnet run --project $project -c Release --no-build
            }
            if ($LASTEXITCODE -ne 0) { $failed += $project }
        }
        if ($failed.Count -gt 0) {
            throw "tests failed: $($failed -join ', ')"
        }
    }

    Write-Host 'CI_LOCAL_OK'
}
finally {
    Pop-Location
}
