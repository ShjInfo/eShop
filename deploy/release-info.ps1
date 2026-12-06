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

$manifest = [ordered]@{
    tag = $Tag
    commit = $commit
    releaseRoot = $root
    builtAt = (Get-Date).ToString('o')
    appHostDllSha256 = $hash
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
