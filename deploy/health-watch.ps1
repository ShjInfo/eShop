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
    Add-Content -LiteralPath $LogPath -Value "$stamp ALERT production health degraded" -Encoding UTF8
    exit 1
}
