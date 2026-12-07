param(
    [string]$LogPath = 'E:\eShop-Data\logs\health-watch.log'
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $LogPath) | Out-Null
$stamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
$local = & curl.exe -s -o NUL -w '%{http_code}' --max-time 5 'http://127.0.0.1:8080/gateway/health'
$cloud = & curl.exe -k -s -o NUL -w '%{http_code}' --max-time 8 -H 'Host: jieshanghui.cn' 'https://1.94.227.232/gateway/health'
# readiness：/health 只证明进程活着；数据库就绪与登录页响应才代表真实链路可用（WK-20261208-04）。
# 登录页阈值 2 秒：Resource Saver 暂停或 DB 挂起时 /health 仍 200，这里能抓住。
$db = 'down'
$pgContainer = & docker ps --filter 'name=postgres' --format '{{.Names}}' 2>$null | Select-Object -First 1
if ($pgContainer) {
    & docker exec $pgContainer pg_isready -U postgres -t 3 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) { $db = 'ok' }
}
$loginMs = -1
$loginCode = & curl.exe -s -o NUL -w '%{http_code}' --max-time 5 'http://127.0.0.1:5223/Account/Login'
if ($loginCode -eq '200') {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    & curl.exe -s -o NUL --max-time 5 'http://127.0.0.1:5223/Account/Login' | Out-Null
    $sw.Stop(); $loginMs = [int]$sw.ElapsedMilliseconds
}
$login = if ($loginCode -eq '200' -and $loginMs -ge 0 -and $loginMs -le 2000) { 'ok' } else { "degraded($loginCode,${loginMs}ms)" }
$line = "$stamp local=$local cloud=$cloud db=$db login=$login"
Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
if ($local -ne '200' -or $cloud -ne '200' -or $db -ne 'ok' -or $login -ne 'ok') {
    $message = "production health degraded local=$local cloud=$cloud db=$db login=$login"
    Add-Content -LiteralPath $LogPath -Value "$stamp ALERT $message" -Encoding UTF8
    & eventcreate.exe /T ERROR /ID 9001 /L APPLICATION /SO eShop /D $message 2>$null | Out-Null
    if ($env:ESHOP_ALERT_WEBHOOK) {
        try {
            Invoke-RestMethod -Uri $env:ESHOP_ALERT_WEBHOOK -Method Post -ContentType 'application/json' -TimeoutSec 10 `
                -Body (@{ text = "eShop $message" } | ConvertTo-Json) | Out-Null
        } catch {
            Add-Content -LiteralPath $LogPath -Value "$stamp ALERT webhook failed: $($_.Exception.Message)" -Encoding UTF8
        }
    }
    exit 1
}
