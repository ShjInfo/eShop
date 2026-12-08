<#
.SYNOPSIS
    启动 eShop 平台本地编排（Aspire AppHost），并把对外地址固定下来。

.DESCRIPTION
    生产/联调环境的唯一启动入口，替代原先放在 C:\Windows\Temp 里的手工 cmd
    （那个文件会被临时目录清理删掉，机器一重启隧道还在、后端却起不来）。

    对外地址不入库（WK-20261208-11），优先级：
    命令行参数 > 环境变量 PlatformGateway__PublicUrl > appsettings.json > 本机密钥存储
    （开发编号或生产编号的 PlatformGateway:PublicUrl）。

    为什么必须走这里：
    - 网关 GatewayExtensions 强制 PublicUrl 必须是无路径的 HTTPS，否则启动即抛异常；
    - 身份 issuer 由 <PublicUrl>/identity 派生，值一变所有已签发令牌立即失效；
    - 进程级 AllowedHosts 会被所有子项目继承（历史上 400 Invalid Hostname 的根因），
      只能由 AppHost 自己按资源注入，所以这里先把它从环境里清掉。

.PARAMETER PublicUrl
    对外站点地址，末尾斜杠会被去掉，必须是无路径的 https。
.PARAMETER Configuration
    Release（默认）或 Debug。
.PARAMETER CheckOnly
    只解析并打印将要使用的配置，不启动任何进程。
.PARAMETER NoRestart
    进程退出后不自动重启（前台调试用）。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\start-platform.ps1 -CheckOnly

.EXAMPLE
    .\deploy\start-platform.ps1 -EnableDevEndpoints -EnableHealthEndpoints

.EXAMPLE
    # 生产入口：环境名 Production，开发便利关闭，健康端点显式开启
    .\deploy\start-platform.ps1 -EnvironmentName Production -EnableHealthEndpoints
#>
[CmdletBinding()]
param(
    [string]$PublicUrl,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [int]$RestartDelaySeconds = 15,
    [ValidateSet('Development', 'Production')][string]$EnvironmentName = 'Development',
    [switch]$EnableDevEndpoints,
    [switch]$EnableHealthEndpoints,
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

if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    # 配置分层（WK-20261208-11）：仓库 appsettings 不再写生产域名；回退本机密钥存储。
    # 生产副本由 export-release.ps1 恢复生产编号；开发机两个编号都尝试。
    foreach ($secretsId in 'b99dbce4-17d4-41d2-858a-2b0529d60bb8', '9ac895bc-31eb-485a-b04b-f5e4b6f96ca3') {
        $secretsPath = Join-Path $env:APPDATA "Microsoft\UserSecrets\$secretsId\secrets.json"
        $secrets = Read-JsonConfig $secretsPath
        $candidate = Get-ConfigValue $secrets 'PlatformGateway:PublicUrl'
        if (-not [string]::IsNullOrWhiteSpace($candidate)) { $PublicUrl = $candidate; break }
    }
}

if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    throw "未能确定对外地址：没有 -PublicUrl 参数、PlatformGateway__PublicUrl 环境变量，$settings 与本机密钥存储也都没有 PlatformGateway:PublicUrl。"
}

$PublicUrl = $PublicUrl.Trim().TrimEnd('/')
$parsed = $null
if (-not [Uri]::TryCreate($PublicUrl, [UriKind]::Absolute, [ref]$parsed) -or
    $parsed.Scheme -ne 'https' -or $parsed.AbsolutePath -ne '/') {
    throw "PublicUrl 必须是无路径的 HTTPS 地址（例如 https://jieshanghui.cn），当前值：$PublicUrl"
}

Write-Host "对外地址 (PlatformGateway:PublicUrl) : $PublicUrl"
Write-Host "身份 issuer                          : $PublicUrl/identity"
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
# 网关不再消费移动域名；这里清掉可能从父进程继承的旧值，避免误导。
Remove-Item Env:\MobileBff__PublicHost -ErrorAction SilentlyContinue
# AppHost 启动时会再清一次；这里先清，避免从父进程继承后污染所有子项目。
Remove-Item Env:\AllowedHosts -ErrorAction SilentlyContinue
# 直接运行 AppHost DLL，避免 `dotnet run` 进入 Aspire CLI 的证书交互提示。
# 环境名只表达环境（WK-20261208-06）：开发默认 Development，生产入口显式 -EnvironmentName Production。
$env:ASPNETCORE_ENVIRONMENT = $EnvironmentName
$env:DOTNET_ENVIRONMENT = $EnvironmentName
# 开发便利显式开关：默认关闭；开发/联调入口显式 -EnableDevEndpoints。生产不传即关闭。
if ($EnableDevEndpoints) { $env:ESHOP_ENABLE_DEV_ENDPOINTS = 'true' } else { Remove-Item Env:\ESHOP_ENABLE_DEV_ENDPOINTS -ErrorAction SilentlyContinue }
# 健康端点运维开关：Production 需显式 -EnableHealthEndpoints 才有 /health（巡检依赖）。
if ($EnableHealthEndpoints) { $env:ESHOP_ENABLE_HEALTH_ENDPOINTS = 'true' } else { Remove-Item Env:\ESHOP_ENABLE_HEALTH_ENDPOINTS -ErrorAction SilentlyContinue }
# 直接运行没有 launch profile；统一走 HTTP 端点，避免 platform-admin-api 只有 http
# 而 platformAdminEndpoint 仍按 https 解析，导致平台管理服务 FailedToStart。
$env:ESHOP_USE_HTTP_ENDPOINTS = '1'
# 服务账户是 LocalSystem，没有 Administrator 的 CurrentUser 开发证书；给仍使用
# HTTPS 的端点提供同一张 localhost 证书（空密码 PFX，仅本机可读）。
$env:ASPNETCORE_Kestrel__Certificates__Default__Path = 'C:\ProgramData\eShop\devcert.pfx'
$env:ASPNETCORE_Kestrel__Certificates__Default__Password = ''

# 同机拆卷（WK-20261208-08）：仓库编排默认卷已改为开发独立卷 eshop-dev-postgres-data。
# 生产必须显式钉住生产卷，不依赖任何本机默认值；Development 分支不做钉住，
# 由仓库开发密钥（独立 UserSecretsId）提供开发卷，开发默认连不到生产。
$prodPostgresVolume = 'eshop-postgres-data'
if ($EnvironmentName -eq 'Production') {
    $env:Postgres__DataVolume = $prodPostgresVolume
} else {
    Remove-Item Env:\Postgres__DataVolume -ErrorAction SilentlyContinue
}

# 生产复用既有数据卷：Aspire 随机密码/随机端口与卷内已初始化密码不符（WK-20261208-06）。
# 这里用固定端口容器接管数据卷，密码读本地配置（不入库），编排只注入连接串不再自建 postgres。
if ($EnvironmentName -eq 'Production') {
    # appsettings 含 // 注释，ConvertFrom-Json 会失败；用正则提取 Postgres 段。
    $settingsRaw = Get-Content $settings -Raw
    $pgPassword = if ($settingsRaw -match '"Password"\s*:\s*"([^"]+)"') { $Matches[1] } else { $null }
    $pgPort = if ($settingsRaw -match '"FixedPort"\s*:\s*"([^"]+)"') { $Matches[1] } else { $null }
    if (-not $pgPassword -or -not $pgPort) { throw '生产模式需 appsettings 配置 Postgres:Password 与 Postgres:FixedPort' }
    $pgName = 'eshop-prod-postgres'
    $existing = & docker ps -a --filter "name=^${pgName}$" --format '{{.Names}}'
    if (-not $existing) {
        & docker run -d --name $pgName --restart unless-stopped -p "127.0.0.1:${pgPort}:5432" -v "${prodPostgresVolume}:/var/lib/postgresql/data" -e POSTGRES_PASSWORD=$pgPassword ankane/pgvector:latest
        if ($LASTEXITCODE -ne 0) { throw "创建固定端口 postgres 容器失败" }
    } else {
        & docker start $pgName | Out-Null
    }
    # 等数据库就绪
    for ($i = 0; $i -lt 30; $i++) {
        & docker exec $pgName pg_isready -U postgres 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { break }
        Start-Sleep -Seconds 2
    }
}

$dotnet = Get-Command dotnet -ErrorAction Stop
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$logPath = Join-Path $logDir ("apphost-{0}.log" -f (Get-Date -Format 'yyyyMMdd'))
$appHostDll = Join-Path $repoRoot ("artifacts\bin\eShop.AppHost\{0}\eShop.AppHost.dll" -f $Configuration.ToLowerInvariant())

Add-Content -LiteralPath $logPath -Value "[$((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))] 构建 AppHost $Configuration" -Encoding UTF8
& $dotnet.Source build $project -c $Configuration --nologo 2>&1 | Tee-Object -FilePath $logPath -Append
if ($LASTEXITCODE -ne 0) { throw "AppHost 构建失败，退出码 $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $appHostDll)) { throw "找不到 AppHost 输出：$appHostDll" }

while ($true) {
    $started = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    $banner = "[$started] 启动 AppHost  PublicUrl=$PublicUrl  Configuration=$Configuration  Dll=$appHostDll"
    Add-Content -LiteralPath $logPath -Value $banner -Encoding UTF8
    Write-Host $banner

    Set-Location -LiteralPath $repoRoot
    & $dotnet.Source $appHostDll 2>&1 | Tee-Object -FilePath $logPath -Append
    $exitCode = $LASTEXITCODE

    $ended = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    $trailer = "[$ended] AppHost 退出，退出码 $exitCode"
    Add-Content -LiteralPath $logPath -Value $trailer -Encoding UTF8
    Write-Host $trailer -ForegroundColor Yellow

    if ($NoRestart) { exit $exitCode }
    Write-Host "将在 $RestartDelaySeconds 秒后重启；日志：$logPath" -ForegroundColor Yellow
    Start-Sleep -Seconds $RestartDelaySeconds
}
