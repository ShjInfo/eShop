<#
.SYNOPSIS
  P2 结构边界检查：Contracts / Presentation / Server 的引用方向，以及已迁移契约不得再走文件链接。
.DESCRIPTION
  这是渐进拆分的护栏，不是完整架构证明。失败时返回非零，供本地和 CI 调用。
#>
param(
    [string]$RepositoryRoot = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path $RepositoryRoot).Path
$errors = [System.Collections.Generic.List[string]]::new()

function Read-Project([string]$path) {
    [xml]$xml = Get-Content -LiteralPath $path -Raw
    $refs = @()
    foreach ($group in $xml.Project.ItemGroup) {
        if ($null -eq $group) { continue }
        foreach ($reference in $group.ProjectReference) {
            if ($null -ne $reference.Include) { $refs += $reference.Include }
        }
    }
    [pscustomobject]@{ Path = $path; References = $refs }
}

$projects = @{}
Get-ChildItem -Path (Join-Path $root 'src') -Recurse -Filter *.csproj |
    ForEach-Object { $projects[$_.FullName] = Read-Project $_.FullName }

$contracts = Join-Path $root 'src/Contracts/Contracts.csproj'
$presentation = Join-Path $root 'src/Presentation/Presentation.csproj'
$server = Join-Path $root 'src/Server/Server.csproj'
$core = Join-Path $root 'src/Shop.Core/Shop.Core.csproj'
$serviceDefaults = Join-Path $root 'src/eShop.ServiceDefaults/eShop.ServiceDefaults.csproj'
$shopBackups = Join-Path $root 'src/Shop.Backups/Shop.Backups.csproj'

function Assert-References([string]$project, [string[]]$allowed) {
    if (-not $projects.ContainsKey($project)) {
        $errors.Add("缺少工程：$project")
        return
    }
    $base = Split-Path -Parent $project
    foreach ($reference in $projects[$project].References) {
        $resolved = [System.IO.Path]::GetFullPath((Join-Path $base $reference))
        if ($allowed -notcontains $resolved) {
            $errors.Add("引用方向不允许：$([System.IO.Path]::GetFileName($project)) -> $reference")
        }
    }
}

Assert-References $contracts @()
Assert-References $presentation @($contracts)
Assert-References $server @($contracts)
Assert-References $core @($contracts, $presentation, $server, $serviceDefaults, $shopBackups)

# 四个 Shop 宿主只能引用 Core，不得再复制 Shop.API / ShopHost.Runtime 源码。
foreach ($hostProject in @(
    'src/PlatformAdmin.API/PlatformAdmin.API.csproj',
    'src/ShopAdmin.API/ShopAdmin.API.csproj',
    'src/ShopHost.Runtime/ShopHost.Runtime.csproj'
)) {
    $project = Join-Path $root $hostProject
    if (-not $projects.ContainsKey($project)) { $errors.Add("缺少宿主：$hostProject"); continue }
    $base = Split-Path -Parent $project
    $hasCore = $false
    foreach ($reference in $projects[$project].References) {
        $resolved = [System.IO.Path]::GetFullPath((Join-Path $base $reference))
        if ($resolved -eq $core) { $hasCore = $true }
    }
    if (-not $hasCore) { $errors.Add("宿主未引用 Shop.Core：$hostProject") }
    $text = Get-Content -LiteralPath $project -Raw
    if ($text -match '<Compile\s+Include="[^"]*(Shop\.API|ShopHost\.Runtime)[^"]*"') {
        $errors.Add("宿主仍复制 Shop 源码：$hostProject")
    }
}

# Shop.API 只允许 Program/GlobalUsings 两个自身编译项。
$shopApi = Join-Path $root 'src/Shop.API/Shop.API.csproj'
if (Test-Path $shopApi) {
    $text = Get-Content -LiteralPath $shopApi -Raw
    [regex]::Matches($text, '<Compile\s+Include="([^"]+)"') | ForEach-Object {
        $item = $_.Groups[1].Value
        if ($item -notin @('Program.cs', 'GlobalUsings.cs')) {
            $errors.Add("Shop.API 仍编译实现文件：$item")
        }
    }
}

# 客户端不得反向引用服务端库；WebApp 是 Blazor 服务端宿主，允许引用 Server。
$client = Join-Path $root 'src/ClientApp/ClientApp.csproj'
if ($projects.ContainsKey($client)) {
    $base = Split-Path -Parent $client
    foreach ($reference in $projects[$client].References) {
        $resolved = [System.IO.Path]::GetFullPath((Join-Path $base $reference))
        if ($resolved -eq $server) {
            $errors.Add('引用方向不允许：ClientApp 不得引用 Server')
        }
    }
}

$migrated = @(
    'AccountDeviceContracts.cs',
    'ProductDisplay.cs',
    'MessageBadgeDisplay.cs',
    'PaymentWebhookSignature.cs'
)
Get-ChildItem -Path (Join-Path $root 'src'), (Join-Path $root 'tools') -Recurse -Filter *.csproj |
    ForEach-Object {
        $text = Get-Content -LiteralPath $_.FullName -Raw
        foreach ($file in $migrated) {
            if ($text -match [regex]::Escape($file)) {
                $errors.Add("已迁移文件仍走文件链接：$($_.FullName) -> $file")
            }
        }
    }

$linkCount = (Get-ChildItem -Path (Join-Path $root 'src') -Recurse -Filter *.csproj |
    Select-String -Pattern '<Compile Include=' | Measure-Object).Count

Write-Host "P2 边界检查：Contracts/Presentation/Server/Shop.Core 与四个 Shop 宿主；Compile Include 计数=$linkCount"
if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Host "FAIL $_" -ForegroundColor Red }
    exit 1
}
Write-Host 'PASS'
exit 0
