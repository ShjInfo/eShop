param(
    [string]$LogPath = 'E:\eShop-Data\logs\health-watch.log'
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $LogPath) | Out-Null
$stamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
$local = & curl.exe -s -o NUL -w '%{http_code}' --max-time 5 'http://127.0.0.1:8080/gateway/health'
$cloud = & curl.exe -k -s -o NUL -w '%{http_code}' --max-time 8 -H 'Host: jieshanghui.cn' 'https://1.94.227.232/gateway/health'
$line = "$stamp local=$local cloud=$cloud"
Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
if ($local -ne '200' -or $cloud -ne '200') {
    $message = "production health degraded local=$local cloud=$cloud"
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
