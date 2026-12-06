param(
    [switch]$Seed,
    [switch]$Reset,
    [switch]$Checkpoint,
    [string]$VMName = 'eShop-Preprod-WK19',
    [string]$CheckpointName = 'Pilot-R1-Baseline-20261206',
    [string]$Guest = '172.25.66.160',
    [string]$KeyPath = 'G:\eShop-Preprod-WK19\operator',
    [string]$PostgresContainer = 'eshop-wk19-preprod-postgres-1',
    [string]$ShopDatabase = 'wk19_shop_0000000001',
    [switch]$Confirm
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$seedDir = Join-Path $here 'seed-pilot'
$sshArgs = @('-i', $KeyPath, '-o', 'IdentitiesOnly=yes', '-o', 'StrictHostKeyChecking=no')

function Invoke-Ssh([string]$command) {
    & ssh @sshArgs "wk19ops@$Guest" $command
    if ($LASTEXITCODE -ne 0) { throw "ssh failed: $command" }
}

function Wait-Health([int]$seconds = 120) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        $code = & curl.exe -k -s -o NUL -w '%{http_code}' --max-time 3 "https://$Guest/gateway/health"
        if ($code -eq '200') { return $true }
        Start-Sleep -Seconds 3
    }
    return $false
}

$actions = @()
if ($Seed) { $actions += 'seed' }
if ($Reset) { $actions += 'reset' }
if ($Checkpoint) { $actions += 'checkpoint' }
if ($actions.Count -ne 1) {
    throw '请指定 -Seed、-Reset 或 -Checkpoint 之一。'
}

if ($Checkpoint) {
    $existing = Get-VMCheckpoint -VMName $VMName | Where-Object Name -eq $CheckpointName
    if ($existing) { throw "检查点已存在：$CheckpointName" }
    Checkpoint-VM -Name $VMName -SnapshotName $CheckpointName
    Write-Host "已创建检查点：$CheckpointName"
    return
}

if ($Reset) {
    if (-not $Confirm) { throw 'Reset 会回滚预发布 VM；确认请加 -Confirm。' }
    if ($VMName -ne 'eShop-Preprod-WK19') { throw '拒绝重置非预发布 VM。' }
    $cp = Get-VMCheckpoint -VMName $VMName | Where-Object Name -eq $CheckpointName
    if (-not $cp) { throw "找不到检查点：$CheckpointName" }
    Stop-VM -Name $VMName -Force
    Restore-VMCheckpoint -Name $CheckpointName -VMName $VMName -Confirm:$false
    Start-VM -Name $VMName
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 5
        try { Invoke-Ssh 'true'; break } catch { if ($i -eq 59) { throw } }
    }
    if (-not (Wait-Health 180)) { throw '预发布回滚后健康检查未通过' }
    Write-Host '已回滚到基线并恢复健康。'
    return
}

if ($Seed) {
    $files = @(
        @{ Local = '01-identity.sql'; Database = 'identitydb' },
        @{ Local = '02-persons.sql'; Database = 'platformdb' },
        @{ Local = '04-shop-application.sql'; Database = 'platformdb' },
        @{ Local = '03-product.sql'; Database = $ShopDatabase }
    )
    foreach ($file in $files) {
        $local = Join-Path $seedDir $file.Local
        if (-not (Test-Path -LiteralPath $local)) { throw "缺少种子文件：$local" }
        $remote = "/tmp/$($file.Local)"
        & scp @sshArgs $local "wk19ops@${Guest}:$remote"
        if ($LASTEXITCODE -ne 0) { throw "scp failed: $($file.Local)" }
        Invoke-Ssh "docker cp $remote ${PostgresContainer}:/tmp/$($file.Local) && docker exec $PostgresContainer psql -U wk19 -d $($file.Database) -v ON_ERROR_STOP=1 -f /tmp/$($file.Local)"
    }
    Write-Host '种子数据已执行；仅适用于全新预发布环境。已有数据请用 -Reset 恢复基线。'
}
