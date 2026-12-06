param(
    [switch]$SkipTests,
    [switch]$Full
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$testTemp = 'C:\Users\Administrator\AppData\Local\Temp\eShopTests'
New-Item -ItemType Directory -Force -Path $testTemp | Out-Null
$env:TEMP = $testTemp
$env:TMP = $testTemp
$env:TMPDIR = $testTemp
Push-Location $root
try {
    # eShop.Web.slnf 沿用上游样例范围，不含 Shop.API、PlatformAdmin.API、ShopAdmin.API 与
    # ShopHost.Runtime，这些工程此前从未被门禁编译。eShop.Server.slnf 覆盖全部服务端工程
    # 与测试工程，只排除需要 MAUI 工作负载的 ClientApp、Amap.Maui、HybridApp。
    dotnet build eShop.Server.slnf -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "server build failed: $LASTEXITCODE" }

    if (-not $SkipTests) {
        $projects = @(
            'tests/PlatformAdmin.UnitTests/PlatformAdmin.UnitTests.csproj',
            'tests/WebApp.UnitTests/WebApp.UnitTests.csproj',
            'tests/PlatformGateway.UnitTests/PlatformGateway.UnitTests.csproj'
        )
        foreach ($project in $projects) {
            if (-not (Test-Path -LiteralPath $project)) { throw "missing test project: $project" }
            dotnet run --project $project -c Release --no-build
            if ($LASTEXITCODE -ne 0) { throw "tests failed: $project" }
        }
    }

    if ($Full) {
        dotnet test eShop.Server.slnf -c Release --no-build --nologo --no-restore
        if ($LASTEXITCODE -ne 0) { throw "full test run failed" }
    }
    Write-Host 'CI_LOCAL_OK'
}
finally {
    Pop-Location
}
