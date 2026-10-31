param(
    [string]$Server = 'localhost',
    [string]$Database = 'wjzc',
    [string]$BackupDirectory = 'C:\Program Files\Microsoft SQL Server\MSSQL15.MSSQLSERVER\MSSQL\Backup',
    [switch]$ApplyMigration
)

$ErrorActionPreference = 'Stop'
$sqlcmd = (Get-Command sqlcmd -ErrorAction Stop).Source
$timestamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$backupFile = Join-Path $BackupDirectory "$Database`_$timestamp.bak"
$backupPathSql = $backupFile.Replace("'", "''")

if (-not (Test-Path -LiteralPath $BackupDirectory -PathType Container)) {
    throw "SQL Server backup directory not found: $BackupDirectory"
}

& $sqlcmd -S $Server -d master -E -b -Q "BACKUP DATABASE [$Database] TO DISK = N'$backupPathSql' WITH COPY_ONLY, CHECKSUM, INIT, STATS = 10;"
if ($LASTEXITCODE -ne 0) { throw "Database backup failed with exit code $LASTEXITCODE" }

& $sqlcmd -S $Server -d master -E -b -Q "RESTORE VERIFYONLY FROM DISK = N'$backupPathSql' WITH CHECKSUM;"
if ($LASTEXITCODE -ne 0) { throw "Backup verification failed with exit code $LASTEXITCODE" }

Write-Host "Verified backup: $backupFile"

if ($ApplyMigration) {
    $migrationFile = Join-Path $PSScriptRoot 'Migrate-Wjzc-LegacyCommerce.sql'
    & $sqlcmd -S $Server -d $Database -E -b -i $migrationFile
    if ($LASTEXITCODE -ne 0) { throw "Database migration failed with exit code $LASTEXITCODE" }
    Write-Host "Migration applied to $Database. Backup retained at $backupFile"
}
