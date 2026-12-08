<#
.SYNOPSIS
    检查本机这套"开发机 + frp"部署是否完整可用。

.DESCRIPTION
    只读检查，不启动也不停止任何进程。覆盖：SDK、网关、身份 issuer、移动 BFF、
    购物车 gRPC 端口、frpc 隧道进程、两个计划任务的状态与最近日志。

    任一项失败时退出码为 1，可直接接在重启流程后面用。

.PARAMETER PublicUrl
    期望的对外地址。未提供时依次读 appsettings.json 与本机密钥存储
    （PlatformGateway:PublicUrl）；都没有则报错（WK-20261208-11）。

.EXAMPLE
    .\deploy\health-check.ps1
#>
[CmdletBinding()]
param(
    [string]$PublicUrl
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$settings = Join-Path $repoRoot 'src\eShop.AppHost\appsettings.json'
$results = New-Object System.Collections.ArrayList

function Read-JsonConfig([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $raw = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
    $lines = $raw -split "`r?`n" | Where-Object { $_ -notmatch '^\s*//' }
    return ($lines -join "`n") | ConvertFrom-Json
}

function Add-Result([string]$Name, [bool]$Ok, [string]$Detail) {
    [void]$results.Add([pscustomobject]@{ 检查 = $Name; 结果 = $(if ($Ok) { 'OK' } else { 'FAIL' }); 说明 = $Detail })
}

function Get-HttpJson([string]$Url) {
    try {
        $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 10
        return [pscustomobject]@{ Ok = $true; Status = [int]$response.StatusCode; Body = $response.Content }
    }
    catch {
        return [pscustomobject]@{ Ok = $false; Status = 0; Body = $_.Exception.Message }
    }
}

$config = Read-JsonConfig $settings
if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    if ($config -and $config.PSObject.Properties['PlatformGateway']) {
        $PublicUrl = $config.PlatformGateway.PublicUrl
    }
}
if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    # 配置分层（WK-20261208-11）：仓库不再写生产域名；回退本机密钥存储，都没有则报错。
    foreach ($secretsId in 'b99dbce4-17d4-41d2-858a-2b0529d60bb8', '9ac895bc-31eb-485a-b04b-f5e4b6f96ca3') {
        $secretsPath = Join-Path $env:APPDATA "Microsoft\UserSecrets\$secretsId\secrets.json"
        $secrets = Read-JsonConfig $secretsPath
        $candidate = if ($secrets -and $secrets.PSObject.Properties['PlatformGateway']) { $secrets.PlatformGateway.PublicUrl } else { $null }
        if (-not [string]::IsNullOrWhiteSpace($candidate)) { $PublicUrl = $candidate; break }
    }
}
if ([string]::IsNullOrWhiteSpace($PublicUrl)) {
    throw '未能确定对外地址：请提供 -PublicUrl 参数，或在本机密钥存储配置 PlatformGateway:PublicUrl。'
}
$expectedIssuer = "$($PublicUrl.TrimEnd('/'))/identity"

# 1. SDK
$dotnetVersion = $null
try { $dotnetVersion = & dotnet --version } catch { $dotnetVersion = $null }
Add-Result 'dotnet SDK' ([bool]$dotnetVersion) $(if ($dotnetVersion) { $dotnetVersion } else { 'PATH 里没有 dotnet' })

# 2. 网关
$health = Get-HttpJson 'http://127.0.0.1:8080/gateway/health'
$healthOk = $health.Ok -and $health.Body -match 'platform-gateway'
Add-Result '平台网关 :8080' $healthOk $(if ($healthOk) { $health.Body.Trim() } else { $health.Body })

# 3. 身份 issuer
$oidc = Get-HttpJson 'http://127.0.0.1:8080/identity/.well-known/openid-configuration'
$issuerOk = $oidc.Ok -and $oidc.Body -match [regex]::Escape($expectedIssuer)
$actualIssuer = if ($oidc.Ok -and $oidc.Body -match '"issuer":"([^"]+)"') { $Matches[1] } else { '(取不到)' }
Add-Result '身份 issuer' $issuerOk "期望 $expectedIssuer，实际 $actualIssuer"

# 4. 移动 BFF
$items = Get-HttpJson 'http://127.0.0.1:11632/catalog-api/api/catalog/items?api-version=1.0&PageSize=1'
$itemsOk = $items.Ok -and $items.Body -match '"count":\s*[1-9]'
Add-Result '移动 BFF :11632' $itemsOk $(if ($itemsOk) { '商品接口返回数据' } else { $items.Body })

# 5. 购物车 gRPC 端口
$grpcListening = $false
try {
    $grpcListening = [bool](Get-NetTCPConnection -State Listen -LocalPort 5221 -ErrorAction SilentlyContinue)
}
catch {
    $grpcListening = [bool](Select-String -InputObject (& netstat -ano) -Pattern ':5221\s+.*LISTENING' -Quiet)
}
Add-Result '购物车 gRPC :5221' $grpcListening $(if ($grpcListening) { '本机监听中' } else { '没有监听，App 加购会失败' })

# 6. frpc 隧道
$frpc = Get-Process frpc -ErrorAction SilentlyContinue
Add-Result 'frpc 隧道进程' ([bool]$frpc) $(if ($frpc) { "PID $($frpc.Id)" } else { '没在跑，外网会 502' })

# 7. 计划任务：优先新的 AtStartup 任务，旧 AtLogOn 任务保留作回滚
$startupTask = Get-ScheduledTask -TaskName 'eShop-AppHost-Startup' -ErrorAction SilentlyContinue
$appTaskName = if ($startupTask -and ([string]$startupTask.State -in @('Ready', 'Running'))) { 'eShop-AppHost-Startup' } else { 'eShop-AppHost' }
foreach ($name in $appTaskName, 'eShopFrpc') {
    $task = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
    $state = if ($task) { [string]$task.State } else { '(不存在)' }
    Add-Result "计划任务 $name" ($state -eq 'Ready' -or $state -eq 'Running') $state
    if ($task) {
        $argument = $task.Actions[0].Arguments
        $target = $task.Actions[0].Execute
        if ($argument -match '-File\s+"?([^"]+)"?') { $target = $Matches[1] }
        elseif ($argument -match '/c\s+"?([^"]+\.(cmd|ps1|exe|bat))"?') { $target = $Matches[1] }
        Add-Result " - 入口文件存在" (Test-Path -LiteralPath $target) $target.Trim('"')
    }
}

# 8. 最近的 AppHost 日志：优先当前任务的工作目录
$logRoot = if ($startupTask -and $appTaskName -eq 'eShop-AppHost-Startup' -and $startupTask.Actions[0].WorkingDirectory) {
    $startupTask.Actions[0].WorkingDirectory
} else { $repoRoot }
$logDir = Join-Path $logRoot 'artifacts\logs'
$latestLog = if (Test-Path -LiteralPath $logDir) { Get-ChildItem -LiteralPath $logDir -Filter 'apphost-*.log' -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1 } else { $null }
if ($latestLog) {
    $errors = @(Select-String -LiteralPath $latestLog.FullName -Pattern 'Unhandled exception|Hosting failed to start' -ErrorAction SilentlyContinue)
    Add-Result '最近 AppHost 日志' (-not $errors) "$($latestLog.Name)：$($errors.Count) 条致命错误"
}
else {
    Add-Result '最近 AppHost 日志' $false '还没有 artifacts\logs\apphost-*.log'
}

$results | Format-Table -AutoSize | Out-String -Width 200 | Write-Host

$failed = @($results | Where-Object { $_.结果 -eq 'FAIL' }).Count
if ($failed -gt 0) {
    Write-Host "$failed 项未通过。" -ForegroundColor Red
    exit 1
}

Write-Host '全部通过。' -ForegroundColor Green
