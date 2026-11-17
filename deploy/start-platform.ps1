<#
.SYNOPSIS
    启动 eShop 平台本地编排（Aspire AppHost），并把对外地址固定下来。

.DESCRIPTION
    生产/联调环境的唯一启动入口，替代原先放在 C:\Windows\Temp 里的手工 cmd
    （那个文件会被临时目录清理删掉，机器一重启隧道还在、后端却起不来）。

    对外地址从 src/eShop.AppHost/appsettings.json 读取：
        PlatformGateway:PublicUrl   例如 https://jieshanghui.cn
        MobileBff:PublicHost        例如 m.jieshanghui.cn
    优先级：命令行参数 > 环境变量 > appsettings.json。

    为什么必须走这里：
    - 网关 GatewayExtensions 强制 PublicUrl 必须是无路径的 HTTPS，否则启动即抛异常；
    - 身份 issuer 由 <PublicUrl>/identity 派生，值一变所有已签发令牌立即失效；
    - 进程级 AllowedHosts 会被所有子项目继承（历史上 400 Invalid Hostname 的根因），
      只能由 AppHost 自己按资源注入，所以这里先把它从环境里清掉。

.PARAMETER PublicUrl
    对外站点地址，末尾斜杠会被去掉，必须是无路径的 https。
.PARAMETER MobileHost
    移动 BFF 的公网主机名，会并入网关 AllowedHosts。
.PARAMETER Configuration
    Release（默认）或 Debug。
.PARAMETER CheckOnly
    只解析并打印将要使用的配置，不启动任何进程。
.PARAMETER NoRestart
    进程退出后不自动重启（前台调试用）。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\start-platform.ps1 -CheckOnly

.EXAMPLE
    .\deploy\start-platform.ps1
#>
[CmdletBinding()]
param(
    [string]$PublicUrl,
    [string]$MobileHost,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [int]$RestartDelaySeconds = 15,
    [switch]$CheckOnly,
    [switch]$NoRestart
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src\eShop.AppHost\eShop.AppHost.csproj'
$settings = Join-Path $repoRoot 'src\eShop.AppHost\appsettings.json'
$logDir = Join-Path $repoRoot 'artifacts\logs'

# appsettings 的 JSON 里允许 // 整行注释（.NET 配置解析器认，ConvertFrom-Json 不认），
# 这里先剥掉整行注释再解析，行内注释不支持，改配置时保持注释独占一行。
function Read-JsonConfig([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $raw = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
    $lines = $raw -split "`r?`n" | Where-Object { $_ -notmatch '^\s*//' }
    return ($lines -join "`n") | ConvertFrom-Json
}

function Get-ConfigValue($Node, [string]$Path) {
    $current = $Node
    foreach ($part in $Path.Split(':')) {
        if ($null -eq $current) { return $null }
        $property = $current.PSObject.Properties[$part]
        if ($null -eq $property) { return $null }
        $current = $property.Value
    }
    return $current
}

$config = Read-JsonConfig $settings

if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    if (-not [string]::IsNullOrWhiteSpace($env:PlatformGateway__PublicUrl)) {
        $PublicUrl = $env:PlatformGateway__PublicUrl
    }
    else {
        $PublicUrl = Get-ConfigValue $config 'PlatformGateway:PublicUrl'
    }
}

if ([string]::IsNullOrWhiteSpace($MobileHost)) {
    if (-not [string]::IsNullOrWhiteSpace($env:MobileBff__PublicHost)) {
        $MobileHost = $env:MobileBff__PublicHost
    }
    else {
        $MobileHost = Get-ConfigValue $config 'MobileBff:PublicHost'
    }
}

if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    throw "未能确定对外地址：$settings 缺少 PlatformGateway:PublicUrl，也没有 -PublicUrl 参数或 PlatformGateway__PublicUrl 环境变量。"
}

$PublicUrl = $PublicUrl.Trim().TrimEnd('/')
$parsed = $null
if (-not [Uri]::TryCreate($PublicUrl, [UriKind]::Absolute, [ref]$parsed) -or
    $parsed.Scheme -ne 'https' -or $parsed.AbsolutePath -ne '/') {
    throw "PublicUrl 必须是无路径的 HTTPS 地址（例如 https://jieshanghui.cn），当前值：$PublicUrl"
}

if ($MobileHost) {
    $MobileHost = $MobileHost.Trim()
    if ([Uri]::CheckHostName($MobileHost) -ne [UriHostNameType]::Dns) {
        throw "MobileBff:PublicHost 必须是 DNS 主机名（例如 m.jieshanghui.cn），当前值：$MobileHost"
    }
}

Write-Host "对外地址 (PlatformGateway:PublicUrl) : $PublicUrl"
Write-Host "身份 issuer                          : $PublicUrl/identity"
Write-Host "移动端主机 (MobileBff:PublicHost)    : $(if ($MobileHost) { $MobileHost } else { '(未配置)' })"
Write-Host "构建配置                             : $Configuration"
Write-Host "项目文件                             : $project"
Write-Host "日志目录                             : $logDir"

if ($CheckOnly) {
    if (-not (Test-Path -LiteralPath $project)) { throw "找不到 AppHost 项目：$project" }
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) { throw '找不到 dotnet，PATH 里没有 SDK。' }
    Write-Host "dotnet                               : $($dotnet.Source) $(& dotnet --version)"
    Write-Host '检查通过，未启动任何进程（-CheckOnly）。'
    return
}

$env:PlatformGateway__PublicUrl = $PublicUrl
if ($MobileHost) {
    $env:MobileBff__PublicHost = $MobileHost
}
else {
    Remove-Item Env:\MobileBff__PublicHost -ErrorAction SilentlyContinue
}
# AppHost 启动时会再清一次；这里先清，避免从父进程继承后污染所有子项目。
Remove-Item Env:\AllowedHosts -ErrorAction SilentlyContinue

New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$logPath = Join-Path $logDir ("apphost-{0}.log" -f (Get-Date -Format 'yyyyMMdd'))

while ($true) {
    $started = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    $banner = "[$started] 启动 AppHost  PublicUrl=$PublicUrl  Configuration=$Configuration"
    Add-Content -LiteralPath $logPath -Value $banner -Encoding UTF8
    Write-Host $banner

    Set-Location -LiteralPath $repoRoot
    & dotnet run --project $project -c $Configuration 2>&1 | Tee-Object -LiteralPath $logPath -Append
    $exitCode = $LASTEXITCODE

    $ended = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    $trailer = "[$ended] AppHost 退出，退出码 $exitCode"
    Add-Content -LiteralPath $logPath -Value $trailer -Encoding UTF8
    Write-Host $trailer -ForegroundColor Yellow

    if ($NoRestart) { exit $exitCode }
    Write-Host "将在 $RestartDelaySeconds 秒后重启；日志：$logPath" -ForegroundColor Yellow
    Start-Sleep -Seconds $RestartDelaySeconds
}
