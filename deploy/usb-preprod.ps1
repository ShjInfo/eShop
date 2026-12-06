param(
    [switch]$Start,
    [switch]$Stop,
    [string]$Guest = '172.25.66.160',
    [int]$Port = 8443,
    [string]$Adb = 'C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe'
)

$ErrorActionPreference = 'Stop'
$actions = @()
if ($Start) { $actions += 'start' }
if ($Stop) { $actions += 'stop' }
if ($actions.Count -ne 1) {
    throw '请指定 -Start 或 -Stop 之一。'
}
if (-not (Test-Path -LiteralPath $Adb)) { throw "找不到 adb：$Adb" }

if ($Stop) {
    & netsh interface portproxy delete v4tov4 listenaddress=127.0.0.1 listenport=$Port 2>$null | Out-Null
    & $Adb reverse --remove "tcp:$Port" 2>$null | Out-Null
    Write-Host "USB 预发布入口已移除：https://localhost:$Port"
    return
}

& netsh interface portproxy delete v4tov4 listenaddress=127.0.0.1 listenport=$Port 2>$null | Out-Null
& netsh interface portproxy add v4tov4 listenaddress=127.0.0.1 listenport=$Port connectaddress=$Guest connectport=443 | Out-Null
& $Adb reverse "tcp:$Port" "tcp:$Port" | Out-Null
$code = & curl.exe -k -s -o NUL -w '%{http_code}' --max-time 5 "https://127.0.0.1:$Port/gateway/health"
if ($code -ne '200') { throw "USB 入口健康检查失败：$code" }
Write-Host "USB 预发布入口已就绪：https://localhost:$Port（手机浏览器会提示自签证书）"
