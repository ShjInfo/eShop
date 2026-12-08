param(
    [Parameter(Mandatory = $true)][string]$ReleaseRoot,
    [string]$Tag = 'prod-2026.12.06'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $ReleaseRoot).Path
$commit = (git -C $root rev-parse HEAD).Trim()
$dll = Join-Path $root 'artifacts\bin\eShop.AppHost\release\eShop.AppHost.dll'
if (-not (Test-Path -LiteralPath $dll)) { throw "找不到 AppHost 产物：$dll" }
$hash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
$schema = (Select-String -Path (Join-Path $root 'src\Shared\ShopSchemaMigrator.cs') -Pattern 'LatestVersion\s*=\s*(\d+)' |
    Select-Object -First 1).Matches.Groups[1].Value

# 全服务 DLL 哈希（WK-20261208-13，评审稿 P0-4）：原清单只覆盖编排器 AppHost，
# 无法证明各服务实际运行版本（曾出现清单值与磁盘 DLL 不符）。这里对 artifacts\bin
# 下全部 release 产物 DLL 逐一登记；缺失 AppHost 之外的关键服务时报警不阻断（兼容
# 仅构建部分工程的历史副本），核对时以本清单与磁盘重算比对。
$serviceDlls = [ordered]@{}
$binRoot = Join-Path $root 'artifacts\bin'
if (Test-Path -LiteralPath $binRoot) {
    Get-ChildItem -LiteralPath $binRoot -Directory | Sort-Object Name | ForEach-Object {
        # 目录名即工程名；主 DLL 与工程同名（artifacts 布局 bin\<Project>\release\<Project>.dll）
        $candidate = Join-Path $_.FullName ("release\" + $_.Name + ".dll")
        if (Test-Path -LiteralPath $candidate) {
            $serviceDlls[$_.Name] = (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash
        }
    }
}
if ($serviceDlls.Count -eq 0) { Write-Warning '未发现任何 release 产物 DLL，清单仅含 AppHost 哈希。' }

$manifest = [ordered]@{
    tag = $Tag
    commit = $commit
    releaseRoot = $root
    builtAt = (Get-Date).ToString('o')
    appHostDllSha256 = $hash
    serviceDllSha256 = $serviceDlls
    shopSchemaTarget = [int]$schema
    storageRoot = 'D:\eShop-Data\hosted-shop-storage'
    host = $env:COMPUTERNAME
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'release.json') -Encoding utf8
$gatewayWww = Join-Path $root 'artifacts\bin\PlatformGateway\release\wwwroot'
if (Test-Path -LiteralPath $gatewayWww) {
    Copy-Item -LiteralPath (Join-Path $root 'release.json') -Destination (Join-Path $gatewayWww 'version.json') -Force
}
$manifest | ConvertTo-Json -Depth 4
