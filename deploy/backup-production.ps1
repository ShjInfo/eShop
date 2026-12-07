param(
    [string]$Container = '',
    [string]$BackupRoot = 'E:\eShop-Data\backups',
    [int]$KeepDays = 7
)

$ErrorActionPreference = 'Stop'
$docker = 'C:\Program Files\Docker\Docker\resources\bin\docker.exe'
if (-not (Test-Path -LiteralPath $docker)) {
    $docker = (Get-Command docker -ErrorAction Stop).Source
}

# Aspire 每次运行会给容器换随机后缀，默认按镜像自动找当前实例，找不到再报错。
if ([string]::IsNullOrWhiteSpace($Container)) {
    $Container = @(& $docker ps --filter 'ancestor=ankane/pgvector:latest' --format '{{.Names}}' |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)[0]
    if ([string]::IsNullOrWhiteSpace($Container)) {
        throw '未找到运行中的 Postgres 容器（ankane/pgvector），请用 -Container 指定。'
    }
}

New-Item -ItemType Directory -Force -Path $BackupRoot | Out-Null
$running = & $docker inspect -f '{{.State.Running}}' $Container 2>$null
if ($running -ne 'true') { throw "postgres container not running: $Container" }

$password = (& $docker exec $Container sh -c 'printf %s "$POSTGRES_PASSWORD"').Trim()
if ([string]::IsNullOrEmpty($password)) { throw 'POSTGRES_PASSWORD is empty' }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $BackupRoot "prod-all-$stamp.sql"
$inside = '/tmp/prod-all-backup.sql'
# 必须在容器内写成文件再拷回：Windows PowerShell 5.1 的 ">" 会先把 psql 的 UTF-8 输出
# 按本地代码页解码、再写成 UTF-16，生成的 .sql 不能被 psql 还原（2026-12-07 事故）。
& $docker exec -e "PGPASSWORD=$password" $Container sh -c "pg_dumpall -U postgres -f $inside"
if ($LASTEXITCODE -ne 0) { throw "pg_dumpall failed: $LASTEXITCODE" }
& $docker cp "${Container}:$inside" $out | Out-Null
if ($LASTEXITCODE -ne 0) { throw "docker cp failed: $LASTEXITCODE" }
& $docker exec $Container rm -f $inside | Out-Null
$size = (Get-Item -LiteralPath $out).Length
if ($size -lt 1MB) { throw "backup too small: $size" }

# 备份必须能直接被 psql 读取：不能是 UTF-16，结尾必须有完成标记。
# 不满足时立刻失败，避免每天生成一份看似成功、实际无法还原的备份。
$head = New-Object byte[] 3
$stream = [IO.File]::OpenRead($out)
try { [void]$stream.Read($head, 0, 3) } finally { $stream.Close() }
if ($head[0] -eq 0xFF -and $head[1] -eq 0xFE) { throw "backup is UTF-16 and not restorable: $out" }
$tail = Get-Content -LiteralPath $out -Tail 5
if (-not ($tail -match 'PostgreSQL database cluster dump complete')) { throw "backup is incomplete: $out" }

Get-ChildItem -LiteralPath $BackupRoot -Filter 'prod-all-*.sql' |
    Where-Object LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) |
    Remove-Item -Force

Write-Host "BACKUP_OK $out $size"
