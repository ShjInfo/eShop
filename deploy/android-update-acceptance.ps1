# Run in PowerShell 7. USB forwarding is active while this foreground helper runs.
[CmdletBinding()]
param(
    [ValidateRange(1024,65535)][int]$Port = 18443,
    [string]$Adb = 'C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe'
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw '请使用 PowerShell 7（pwsh）。' }

. (Join-Path $PSScriptRoot 'dev-update-server.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$settings = Get-UpdateServerSettings android $Port (Join-Path $repo 'dist\selfupdate-android-filing-test')
$null = [IO.Directory]::CreateDirectory((Join-Path $repo 'dist\selfupdate-android-filing-test'))
& $Adb reverse "tcp:$Port" "tcp:$Port"
if ($LASTEXITCODE -ne 0) { throw 'ADB 转发失败，请检查 USB 调试连接。' }
Write-Host "测试地址 $($settings.Base)"
Write-Host "签名构建参数 -AndroidTestCertificateSha256 $($settings.Pin)"
try {
    $arguments = $settings.Arguments
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "HTTPS 测试服务退出，代码 $LASTEXITCODE。" }
} finally {
    & $Adb reverse --remove "tcp:$Port"
}
