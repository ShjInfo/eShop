param(
    [string]$ReleaseRoot = 'D:\eShop-Releases\prod-2026.12.06',
    [string]$TaskName = 'eShop-AppHost-Startup',
    [string]$UserId = "$env:COMPUTERNAME\Administrator",
    [switch]$DisableLegacy
)

$ErrorActionPreference = 'Stop'
$script = Join-Path $ReleaseRoot 'deploy\start-platform.ps1'
if (-not (Test-Path -LiteralPath $script)) { throw "missing start script: $script" }

$action = New-ScheduledTaskAction -Execute 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' `
    -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`"" -WorkingDirectory $ReleaseRoot
$trigger = New-ScheduledTaskTrigger -AtStartup
$principal = New-ScheduledTaskPrincipal -UserId $UserId -LogonType S4U -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero)

Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings | Out-Null
if ($DisableLegacy) {
    Disable-ScheduledTask -TaskName 'eShop-AppHost' -ErrorAction SilentlyContinue | Out-Null
}
Write-Host "installed $TaskName for $ReleaseRoot (AtStartup, S4U, $UserId)"
