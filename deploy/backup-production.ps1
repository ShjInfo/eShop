param(
    [string]$Container = 'postgres-81660f69',
    [string]$BackupRoot = 'D:\eShop-Data\backups',
    [int]$KeepDays = 7
)

$ErrorActionPreference = 'Stop'
$docker = 'C:\Program Files\Docker\Docker\resources\bin\docker.exe'
if (-not (Test-Path -LiteralPath $docker)) {
    $docker = (Get-Command docker -ErrorAction Stop).Source
}

New-Item -ItemType Directory -Force -Path $BackupRoot | Out-Null
$running = & $docker inspect -f '{{.State.Running}}' $Container 2>$null
if ($running -ne 'true') { throw "postgres container not running: $Container" }

$password = (& $docker exec $Container sh -c 'printf %s "$POSTGRES_PASSWORD"').Trim()
if ([string]::IsNullOrEmpty($password)) { throw 'POSTGRES_PASSWORD is empty' }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $BackupRoot "prod-all-$stamp.sql"
& $docker exec -e "PGPASSWORD=$password" $Container pg_dumpall -U postgres > $out
if ($LASTEXITCODE -ne 0) { throw "pg_dumpall failed: $LASTEXITCODE" }
$size = (Get-Item -LiteralPath $out).Length
if ($size -lt 1MB) { throw "backup too small: $size" }

Get-ChildItem -LiteralPath $BackupRoot -Filter 'prod-all-*.sql' |
    Where-Object LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) |
    Remove-Item -Force

Write-Host "BACKUP_OK $out $size"
