<#
.SYNOPSIS
    打包 Android 客户端，生成可直接上传的下载目录（APK + version.json + 页面）。

.DESCRIPTION
    产出放到 <仓库>\dist\download\，里面四样东西：
        index.html            下载页（仓库里 map-mall\download\index.html 的副本）
        clientapp-<版本>.apk  带版本号的安装包
        clientapp-latest.apk  固定名字，页面默认链这个
        version.json          版本/大小/SHA-256，页面启动时读它

    签名走环境变量（csproj 里已经接好）：
        ESHOP_ANDROID_KEYSTORE   keystore 路径
        ESHOP_ANDROID_STOREPASS  店铺密码
        ESHOP_ANDROID_KEYALIAS   别名
        ESHOP_ANDROID_KEYPASS    密钥密码（不填则复用店铺密码）

    缺签名变量时 Release 包装不上，脚本会直接拒绝执行。

.EXAMPLE
    $env:ESHOP_ANDROID_KEYSTORE = 'D:\netmaui\eShop\eshop-release.keystore'
    $env:ESHOP_ANDROID_STOREPASS = '***'
    $env:ESHOP_ANDROID_KEYALIAS  = 'eshop'
    .\deploy\publish-app.ps1 -Version 1.0.3

.EXAMPLE
    # 已经 publish 过，只想重新生成下载目录
    .\deploy\publish-app.ps1 -Version 1.0.3 -SkipBuild
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [int]$VersionCode = 0,
    [string]$OutputDir,
    [string]$RuntimeIdentifier = 'android-arm64',
    [string]$ApiBase = 'https://m.jieshanghui.cn',
    [string]$IdentityBase = 'https://jieshanghui.cn/identity',
    [string]$BasketBase = 'https://grpc.jieshanghui.cn',
    [switch]$SkipBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src\ClientApp\ClientApp.csproj'
if ([string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir = Join-Path $repoRoot 'dist\download' }

Write-Host "仓库      : $repoRoot"
Write-Host "版本      : $Version"
Write-Host "ABI       : $RuntimeIdentifier"
Write-Host "API 基址  : $ApiBase"
Write-Host "身份服务  : $IdentityBase"
Write-Host "购物车    : $BasketBase"
Write-Host "输出目录  : $OutputDir"

if (-not $SkipBuild) {
    $missing = @()
    foreach ($name in 'ESHOP_ANDROID_KEYSTORE', 'ESHOP_ANDROID_STOREPASS', 'ESHOP_ANDROID_KEYALIAS') {
        if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) { $missing += $name }
    }
    if ($missing.Count -gt 0) {
        throw "缺少签名环境变量：$($missing -join '、')。Release 包不签名在真机上装不上，先设置再跑（见本脚本 .EXAMPLE）。"
    }

    $codeArg = if ($VersionCode -gt 0) { "-p:ApplicationVersion=$VersionCode" } else { '-p:ApplicationVersion=1' }
    $publishArgs = @(
        'publish', $project,
        '-f', 'net10.0-android',
        '-c', 'Release',
        "-p:RuntimeIdentifier=$RuntimeIdentifier",
        '-p:MapProvider=Amap',
        "-p:ApplicationDisplayVersion=$Version",
        $codeArg,
        "-p:EshopApiBase=$ApiBase",
        "-p:EshopIdentityBase=$IdentityBase",
        "-p:EshopBasketBase=$BasketBase"
    )
    Write-Host ''
    Write-Host "执行：dotnet $($publishArgs -join ' ')"
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE。" }
}

# 找 publish 出来的 apk：优先 *-Signed.apk
$publishDir = Join-Path $repoRoot "artifacts\bin\ClientApp\release_net10.0-android\$RuntimeIdentifier\publish"
if (-not (Test-Path -LiteralPath $publishDir)) {
    $publishDir = Join-Path $repoRoot "artifacts\bin\ClientApp\release_net10.0-android\publish"
}
if (-not (Test-Path -LiteralPath $publishDir)) { throw "找不到 publish 输出目录：$publishDir" }

$apks = @(Get-ChildItem -LiteralPath $publishDir -Filter '*.apk' -File -ErrorAction SilentlyContinue)
if ($apks.Count -eq 0) { throw "在 $publishDir 下没有找到 apk。" }
$apk = ($apks | Where-Object { $_.Name -match 'Signed' } | Select-Object -First 1)
if (-not $apk) { $apk = $apks | Sort-Object Length -Descending | Select-Object -First 1 }
if ($apk.Name -notmatch 'Signed') {
    Write-Warning "用的是未签名包 $($apk.Name)，真机可能装不上。"
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$versioned = Join-Path $OutputDir "clientapp-$Version.apk"
$latest = Join-Path $OutputDir 'clientapp-latest.apk'
Copy-Item -LiteralPath $apk.FullName -Destination $versioned -Force
Copy-Item -LiteralPath $apk.FullName -Destination $latest -Force

$pageSource = Join-Path $repoRoot 'map-mall\download\index.html'
if (Test-Path -LiteralPath $pageSource) {
    Copy-Item -LiteralPath $pageSource -Destination (Join-Path $OutputDir 'index.html') -Force
}

$sha = (Get-FileHash -LiteralPath $versioned -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item -LiteralPath $versioned).Length
$manifest = [ordered]@{
    version     = $Version
    file        = "clientapp-$Version.apk"
    latest      = 'clientapp-latest.apk'
    size        = $size
    sha256      = $sha
    publishedAt = (Get-Date).ToString('yyyy-MM-dd')
    minAndroid  = '8.0'
    apiBase     = $ApiBase
}
$jsonPath = Join-Path $OutputDir 'version.json'
[IO.File]::WriteAllText($jsonPath, ($manifest | ConvertTo-Json), (New-Object System.Text.UTF8Encoding($false)))

Write-Host ''
Write-Host "完成，产出在：$OutputDir"
Get-ChildItem -LiteralPath $OutputDir -File | Select-Object Name, @{n = 'Size'; e = { '{0:N0} KB' -f ($_.Length / 1KB) } } | Format-Table -AutoSize
Write-Host "SHA-256 : $sha"
Write-Host ''
Write-Host '上传到服务器（先确认站点根目录：nginx -T | grep -E "root|server_name"）：'
Write-Host "  scp -r `"$OutputDir`"/* root@1.94.227.232:/www/wwwroot/jieshanghui.cn/download/"
Write-Host '  ssh root@1.94.227.232 "chmod -R a+r /www/wwwroot/jieshanghui.cn/download && nginx -t && nginx -s reload"'
Write-Host ''
Write-Host '上传后打开 https://jieshanghui.cn/download/ 验证：版本号、大小、SHA-256 与上面一致，且能下载到底。'
