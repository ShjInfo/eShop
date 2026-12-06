<#
.SYNOPSIS
    安装/切换 eShop AppHost Windows 服务（需要管理员权限）。

.DESCRIPTION
    服务以“指定管理员账户”运行，因为 Aspire DCP / 开发证书 / Docker Desktop 都依赖
    该账户的配置；LocalSystem 已验证会在 DCP 证书阶段失败。

    安装成功后停止并禁用 eShop-AppHost 计划任务；如果服务 180 秒内没有恢复
    8080/gateway/health，脚本会自动回滚到计划任务。

.EXAMPLE
    # 先发布服务
    dotnet publish deploy\AppHostService\eShop.AppHostService.csproj -c Release -o deploy\AppHostService\publish

    # 以管理员 PowerShell 运行，按提示输入 Administrator 密码
    .\deploy\install-apphost-service.ps1

.EXAMPLE
    .\deploy\install-apphost-service.ps1 -Rollback
#>
[CmdletBinding()]
param(
    [string]$ServiceName = 'eShopAppHost',
    [string]$ExePath = '',
    [string]$Account = "$env:COMPUTERNAME\Administrator",
    [switch]$Rollback
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$taskName = 'eShop-AppHost'
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $ExePath = Join-Path $PSScriptRoot 'AppHostService\publish\eShop.AppHostService.exe'
}

function Assert-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($id)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw '请以管理员身份运行。'
    }
}

function Wait-TaskHealthy([int]$Seconds = 180) {
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        try {
            $r = Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:8080/gateway/health' -TimeoutSec 3
            if ($r.StatusCode -eq 200) { return $true }
        } catch { }
        Start-Sleep -Seconds 3
    }
    return $false
}

function Stop-ServiceIfExists {
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($null -ne $svc) {
        if ($svc.Status -ne 'Stopped') {
            Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
            (Get-Service -Name $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        }
        sc.exe delete $ServiceName | Out-Null
        Start-Sleep -Seconds 2
    }
}

function Restore-Task {
    Enable-ScheduledTask -TaskName $taskName | Out-Null
    Start-ScheduledTask -TaskName $taskName
    if (Wait-TaskHealthy) { Write-Host '已回滚：eShop-AppHost 计划任务运行，健康检查通过。' }
    else { Write-Warning '已回滚计划任务，但 180 秒内未恢复健康，请检查。' }
}

Assert-Admin

if ($Rollback) {
    Stop-ServiceIfExists
    Restore-Task
    return
}

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "找不到服务程序：$ExePath。先执行 dotnet publish。"
}

$securePassword = Read-Host -AsSecureString "输入 $Account 的密码（仅用于注册服务，脚本不保存明文）"
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePassword)
try { $plainPassword = [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr) }
finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
if ([string]::IsNullOrEmpty($plainPassword)) { throw '未输入密码，已取消。' }

Stop-ServiceIfExists
sc.exe create $ServiceName binPath= "`"$ExePath`"" start= auto DisplayName= "eShop AppHost" | Out-Null
sc.exe description $ServiceName "Starts the eShop Aspire AppHost and waits for Docker Desktop." | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
sc.exe config $ServiceName obj= $Account password= $plainPassword | Out-Null

Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
Disable-ScheduledTask -TaskName $taskName | Out-Null
Get-CimInstance Win32_Process |
    Where-Object { $_.CommandLine -match 'eShop\.AppHost\.dll' -and $_.Name -eq 'dotnet.exe' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

sc.exe start $ServiceName | Out-Null
if (Wait-TaskHealthy) {
    Write-Host '服务已启动，8080/gateway/health 通过；计划任务已禁用。'
    Get-Service $ServiceName | Select-Object Name,Status,StartType
}
else {
    Write-Warning '服务未在 180 秒内恢复健康，回滚到计划任务。'
    Stop-ServiceIfExists
    Restore-Task
    throw '服务启动失败，已回滚。查看 artifacts\logs\apphost-service.log。'
}
