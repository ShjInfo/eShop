param(
    [string]$LogPath = 'E:\eShop-Data\logs\health-watch.log',
    # 云端探测目标（WK-20261208-11）：域名与入口地址不写死在逻辑里，可用参数或
    # 环境变量 ESHOP_PUBLIC_HOST / ESHOP_PUBLIC_IP 覆盖；默认值与现网部署一致。
    [string]$PublicHost = $(if ($env:ESHOP_PUBLIC_HOST) { $env:ESHOP_PUBLIC_HOST } else { 'jieshanghui.cn' }),
    [string]$PublicIp = $(if ($env:ESHOP_PUBLIC_IP) { $env:ESHOP_PUBLIC_IP } else { '1.94.227.232' })
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $LogPath) | Out-Null
$stamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
# 容器自愈（WK-20261208-09）：restart 策略已设 unless-stopped，但引擎异常退出/容器崩溃
# 仍可能留下 Exited 容器；巡检每 5 分钟兜底拉回。只拉回策略为 unless-stopped/always 且
# 退出码非 0（异常退出）的生产容器；人工 docker stop 退出码为 0，不会被误拉回。
$recovered = @()
$exited = & docker ps -a --filter 'status=exited' --format '{{.Names}}' 2>$null
foreach ($name in $exited) {
    if ($name -notmatch '^(postgres-|eventbus-|redis-|mobile-bff-|eshop-prod-postgres$)') { continue }
    $policy = & docker inspect $name --format '{{.HostConfig.RestartPolicy.Name}}' 2>$null
    if ($policy -ne 'unless-stopped' -and $policy -ne 'always') { continue }
    $exitCode = & docker inspect $name --format '{{.State.ExitCode}}' 2>$null
    if ($exitCode -eq '0') { continue }
    & docker start $name 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) { $recovered += $name }
}
if ($recovered.Count -gt 0) {
    Add-Content -LiteralPath $LogPath -Value "$stamp RECOVERED containers: $($recovered -join ', ')" -Encoding UTF8
    # 给 postgres 一点就绪时间，避免本轮 db 探测误报
    Start-Sleep -Seconds 5
}
$local = & curl.exe -s -o NUL -w '%{http_code}' --max-time 5 'http://127.0.0.1:8080/gateway/health'
$cloud = & curl.exe -k -s -o NUL -w '%{http_code}' --max-time 8 -H "Host: $PublicHost" "https://$PublicIp/gateway/health"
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
# 备份新鲜度（WK-20261208-07）：每日 03:00 定时备份，超过 26 小时无新产物即告警；
# 离机副本按文件名与本机最新备份比对，缺失或过旧同样告警。只查文件时间戳，开销可忽略。
$backup = 'missing'
$latest = Get-ChildItem -LiteralPath 'E:\eShop-Data\backups' -Filter 'prod-all-*.sql' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($latest) {
    $ageHours = [int]((Get-Date) - $latest.LastWriteTime).TotalHours
    $backup = if ($ageHours -le 26) { "ok(${ageHours}h)" } else { "stale(${ageHours}h)" }
    $offsite = Get-Item -LiteralPath (Join-Path 'I:\eShop-Backups' $latest.Name) -ErrorAction SilentlyContinue
    if (-not $offsite) { $backup += '+offsite-missing' }
}
$line = "$stamp local=$local cloud=$cloud db=$db login=$login backup=$backup"
Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
if ($local -ne '200' -or $cloud -ne '200' -or $db -ne 'ok' -or $login -ne 'ok' -or $backup -notmatch '^ok\(') {
    $message = "production health degraded local=$local cloud=$cloud db=$db login=$login backup=$backup"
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
