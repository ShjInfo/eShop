[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$Sha256,
    [Parameter(Mandatory)][long]$Size,
    [Parameter(Mandatory)][version]$ExpectedVersion,
    [switch]$DevelopmentChannel
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$channelRoot = if ($DevelopmentChannel) { 'Jieshanghui\ClientAppDev' } else { 'Jieshanghui\ClientApp' }
$expectedRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) $channelRoot
$Root = [IO.Path]::GetFullPath($Root)
if ($Root -ne $expectedRoot) { throw '更新目录必须位于当前用户的 LocalAppData。' }
$current = Join-Path $Root 'current'
$update = Join-Path $Root 'update'
$backupRoot = Join-Path $Root 'backup'
$log = Join-Path $update 'apply.log'
$Zip = [IO.Path]::GetFullPath($Zip)
if ($Zip -ne (Join-Path $update 'update.zip')) { throw '更新包路径无效。' }
$stamp = "$(Get-Date -Format 'yyyyMMdd-HHmmss')-$([guid]::NewGuid().ToString('N'))"
$stage = Join-Path $update "stage-$stamp"
$backup = Join-Path $backupRoot $stamp
$failed = Join-Path $update "failed-$stamp"
$ready = Join-Path $update "ready-$stamp"
$exe = Join-Path $current 'ClientApp.exe'
$lock = $null
$stream = $null
$archive = $null
$stopped = $false
$newStarted = $null
$exitCode = 0

function Write-UpdateLog($message) {
    try { Add-Content -LiteralPath $log -Value ("{0:O} {1}" -f [DateTimeOffset]::Now, $message) -Encoding UTF8 }
    catch { Write-Warning "无法写入更新日志：$($_.Exception.Message)" }
}

try {
    foreach ($dir in $Root,$current,$update,$backupRoot) {
        if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "更新路径包含重解析点：$dir"
        }
    }
    $lock = [IO.File]::Open((Join-Path $update 'apply.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    [IO.File]::Delete((Join-Path $update 'apply.failed'))
    $old = Get-Process -Id $AppPid -ErrorAction SilentlyContinue
    if ($old -and $old.Path -eq $exe) {
        Wait-Process -InputObject $old -Timeout 90
    }
    if (Get-Process -Name ClientApp -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe) {
        throw '当前安装目录仍有客户端进程运行。请关闭后重试。'
    }
    $stopped = $true
    Write-UpdateLog "已等待旧进程退出（PID $AppPid）。"
    if (Test-Path -LiteralPath $exe) {
        $currentVersion = [version](Get-Item -LiteralPath $exe).VersionInfo.FileVersion
        if ($currentVersion.Revision -ge $ExpectedVersion.Revision) { throw '更新包的版本代码未递增。' }
    }

    # Keep the verified ZIP open without write sharing during extraction.
    $stream = [IO.File]::Open($Zip, 'Open', 'Read', 'Read')
    if ($stream.Length -ne $Size) { throw '更新包大小不符。' }
    $hasher = [Security.Cryptography.SHA256]::Create()
    try { $actualHash = [BitConverter]::ToString($hasher.ComputeHash($stream)).Replace('-', '') }
    finally { $hasher.Dispose() }
    if ($actualHash -ine $Sha256) { throw '更新包 SHA-256 不符。' }
    $stream.Position = 0
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipArchive]::new($stream, 'Read', $true)
    $prefix = $stage + [IO.Path]::DirectorySeparatorChar
    foreach ($item in $archive.Entries) {
        $name = $item.FullName
        $destination = [IO.Path]::GetFullPath((Join-Path $stage $name))
        if ($name.Contains(':') -or [IO.Path]::IsPathRooted($name) -or
            !$destination.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
            (($item.ExternalAttributes -shr 16) -band 61440) -eq 40960) {
            throw 'ZIP 中包含不安全的路径。'
        }
    }
    $null = [IO.Directory]::CreateDirectory($stage)
    [IO.Compression.ZipFileExtensions]::ExtractToDirectory($archive, $stage)
    $next = Get-Item -LiteralPath (Join-Path $stage 'ClientApp.exe')
    if ([version]$next.VersionInfo.FileVersion -ne $ExpectedVersion -or
        !(Test-Path -LiteralPath (Join-Path $stage 'ClientApp.dll'))) {
        throw '更新包的 Windows 程序版本或文件与清单不符。'
    }

    $null = [IO.Directory]::CreateDirectory($backupRoot)
    [IO.Directory]::Move($current, $backup)
    [IO.Directory]::Move($stage, $current)
    Write-UpdateLog "已替换 current，旧版本位于 $backup。"
    $env:ESHOP_UPDATE_READY = $ready
    try { $newStarted = Start-Process -FilePath $exe -WorkingDirectory $current -PassThru }
    finally { Remove-Item Env:ESHOP_UPDATE_READY -ErrorAction SilentlyContinue }
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (!(Test-Path -LiteralPath $ready)) {
        if ($newStarted.WaitForExit(250)) { throw "新版启动后意外退出，代码 $($newStarted.ExitCode)。" }
        if ([DateTime]::UtcNow -ge $deadline) {
            $newStarted.Kill()
            $newStarted.WaitForExit()
            throw '新版未完成启动。'
        }
    }
    Write-UpdateLog "已启动新版 $ExpectedVersion（PID $($newStarted.Id)）。"
} catch {
    $exitCode = 1
    if ($lock) {
        Write-UpdateLog "更新失败：$($_.Exception.Message)"
        try { [IO.File]::WriteAllText((Join-Path $update 'apply.failed'), '') } catch { Write-UpdateLog '无法记录更新失败通知。' }
    }
    if ($stopped) {
        try {
            if (Test-Path -LiteralPath $backup) {
                if (Test-Path -LiteralPath $current) { [IO.Directory]::Move($current, $failed) }
                [IO.Directory]::Move($backup, $current)
                Write-UpdateLog '已从 backup 恢复旧版本。'
            }
            if (Test-Path -LiteralPath $exe) {
                Start-Process -FilePath $exe -WorkingDirectory $current
                Write-UpdateLog '已重新启动旧版本。'
            }
        } catch { Write-UpdateLog "回滚失败：$($_.Exception.Message)" }
    }
} finally {
    if ($archive) { $archive.Dispose() }
    if ($stream) { $stream.Dispose() }
    if ($lock) {
        try { [IO.File]::Delete($ready) } catch { Write-UpdateLog "清理启动标记失败：$($_.Exception.Message)" }
        try { [IO.File]::Delete($Zip) } catch { Write-UpdateLog "清理 ZIP 失败：$($_.Exception.Message)" }
        foreach ($dir in $stage,$failed,$backup) {
            if ($dir -eq $backup -and $exitCode -ne 0) { continue }
            if (!(Test-Path -LiteralPath $dir)) { continue }
            $resolved = (Resolve-Path -LiteralPath $dir).Path
            if ($resolved -eq $dir -and ($resolved.StartsWith($update + '\') -or $resolved.StartsWith($backupRoot + '\'))) {
                try { Remove-Item -LiteralPath $resolved -Recurse -Force }
                catch { Write-UpdateLog "清理目录失败：$($_.Exception.Message)" }
            }
        }
        $lock.Dispose()
    }
    $tempFolder = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if ($PSCommandPath.StartsWith($tempFolder, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($PSCommandPath) -match '^eshop-apply-[a-f0-9]{32}\.ps1$') {
        [IO.File]::Delete($PSCommandPath)
    }
}
exit $exitCode
