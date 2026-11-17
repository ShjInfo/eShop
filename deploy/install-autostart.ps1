<#
.SYNOPSIS
    注册/更新 eShop 的两个开机自启计划任务（需要管理员权限）。

.DESCRIPTION
    1) eShop-AppHost —— 登录后运行 deploy\start-platform.ps1，进程崩溃后自动重启；
    2) eShopFrpc    —— 登录后运行 deploy\frpc-loop.cmd，隧道断开 5 秒重连。

    历史问题：旧任务指向 C:\Windows\Temp\run-eshop-apphost.cmd，该文件会被临时目录清理删掉，
    机器重启后隧道仍在、后端却起不来，外网表现为 502；旧任务还带 8 小时执行上限，
    跑满 8 小时会被计划任务杀掉。本脚本把入口固定在仓库里，并取消执行时长限制。

.PARAMETER FrpDir
    frpc.exe 与 frpc-local.toml 所在目录，默认取 ESHOP_FRP_DIR，否则 E:\deepSeekTemp\deploy。
.PARAMETER User
    任务运行账号，默认当前用户。
.PARAMETER Unregister
    删除这两个任务，用于回滚。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\install-autostart.ps1

.EXAMPLE
    .\deploy\install-autostart.ps1 -Unregister
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$FrpDir,
    [string]$User,
    [switch]$Unregister
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$startScript = Join-Path $repoRoot 'deploy\start-platform.ps1'
$frpcLoop = Join-Path $repoRoot 'deploy\frpc-loop.cmd'

if ([string]::IsNullOrWhiteSpace($FrpDir)) {
    $FrpDir = if (-not [string]::IsNullOrWhiteSpace($env:ESHOP_FRP_DIR)) { $env:ESHOP_FRP_DIR } else { 'E:\deepSeekTemp\deploy' }
}

if ([string]::IsNullOrWhiteSpace($User)) {
    $User = "$env:USERDOMAIN\$env:USERNAME"
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    throw "注册计划任务需要管理员权限。请用管理员身份重开终端，或执行：Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"'"
}

$pc = '127.0.0.1'

if ($Unregister) {
    foreach ($name in 'eShop-AppHost', 'eShopFrpc') {
        if ($PSCmdlet.ShouldProcess($name, '删除计划任务')) {
            Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
            Write-Host "已删除计划任务：$name"
        }
    }
    return
}

if (-not (Test-Path -LiteralPath $startScript)) { throw "找不到启动脚本：$startScript" }
if (-not (Test-Path -LiteralPath $frpcLoop)) { throw "找不到隧道脚本：$frpcLoop" }

$psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$cmdExe = Join-Path $env:SystemRoot 'System32\cmd.exe'

# 取消执行时长限制（零 = 不限），崩溃后由脚本自身的重启循环兜底。
try {
    $settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -StartWhenAvailable `
        -MultipleInstances IgnoreNew `
        -ExecutionTimeLimit ([TimeSpan]::Zero)
}
catch {
    throw "注册计划任务被拒绝：$($_.Exception.Message)`n需要用管理员身份（完整令牌）重开终端再执行：`n  Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"'"
}

$taskPrincipal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Highest
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $User

$appHostAction = New-ScheduledTaskAction `
    -Execute $psExe `
    -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$startScript`"" `
    -WorkingDirectory $repoRoot

$frpcAction = New-ScheduledTaskAction `
    -Execute $cmdExe `
    -Argument "/c `"$frpcLoop`"" `
    -WorkingDirectory (Join-Path $repoRoot 'deploy')

$tasks = @(
    @{ Name = 'eShop-AppHost'; Action = $appHostAction; Description = 'eShop 平台本地编排（Aspire AppHost）' },
    @{ Name = 'eShopFrpc'; Action = $frpcAction; Description = 'eShop frp 隧道（frpc 断线重连）' }
)

foreach ($task in $tasks) {
    if ($PSCmdlet.ShouldProcess($task.Name, '注册计划任务')) {
        try {
            Register-ScheduledTask `
                -TaskName $task.Name `
                -Action $task.Action `
                -Trigger $trigger `
                -Principal $taskPrincipal `
                -Settings $settings `
                -Description $task.Description `
                -Force | Out-Null
            Write-Host "已注册计划任务：$($task.Name)"
        }
        catch {
            throw "注册计划任务 $($task.Name) 失败：$($_.Exception.Message)`n需要用管理员身份（完整令牌）重开终端再执行。"
        }
    }
}

Write-Host ''
Write-Host '当前状态：'
Get-ScheduledTask -TaskName 'eShop-AppHost', 'eShopFrpc' |
    Select-Object TaskName, State |
    Format-Table -AutoSize |
    Out-String |
    Write-Host

Write-Host "隧道运行目录：$FrpDir"
if (-not (Test-Path -LiteralPath (Join-Path $FrpDir 'frpc.exe'))) {
    Write-Warning "该目录下没有 frpc.exe，eShopFrpc 启动后会立刻退出。用 -FrpDir 指定正确目录，或设置 ESHOP_FRP_DIR。"
}
if (-not (Test-Path -LiteralPath (Join-Path $FrpDir 'frpc-local.toml'))) {
    Write-Warning "该目录下没有 frpc-local.toml（含 token，不入库），请从部署机上拷贝。"
}

Write-Host ''
Write-Host '让新配置立即生效（会短暂中断外网访问）：'
Write-Host '  Stop-ScheduledTask  -TaskName eShop-AppHost, eShopFrpc'
Write-Host '  Start-ScheduledTask -TaskName eShopFrpc'
Write-Host '  Start-ScheduledTask -TaskName eShop-AppHost'
Write-Host '随后自检：.\deploy\health-check.ps1'
