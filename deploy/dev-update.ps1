[CmdletBinding()]
param(
    [ValidateSet('android','windows')][string]$Platform = 'android',
    [switch]$Bump,
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')][string]$Version,
    [ValidateRange(1,65534)][int]$VersionCode,
    [ValidateRange(1,65534)][int]$MinVersionCode = 1,
    [ValidateRange(0,65534)][int]$Keep = 3,
    [string]$SigningStore = (Join-Path $env:LOCALAPPDATA 'Jieshanghui\dev\signing.xml'),
    [string]$Adb,
    [switch]$Watch
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($PSVersionTable.PSVersion.Major -lt 7) { throw '请使用 PowerShell 7（pwsh）。' }
$clock = [Diagnostics.Stopwatch]::StartNew()
$repo = Split-Path -Parent $PSScriptRoot
$port = if ($Platform -eq 'android') { 18443 } else { 18444 }
$app = 'cn.jieshanghui.app.updateacceptance'
$channel = if ($Platform -eq 'android') { 'selfupdate-android-filing-test' } else { 'selfupdate-windows-test' }
$root = Join-Path $repo "dist\$channel"
$manifestPath = Join-Path $root "version-$Platform.json"
$packageStem = if ($Platform -eq 'android') { 'clientapp-' } else { 'clientapp-win-' }
$extension = if ($Platform -eq 'android') { 'apk' } else { 'zip' }
$pattern = '^' + $packageStem + '(\d+\.\d+\.\d+(?:\.\d+)?)\.' + $extension + '$'

. (Join-Path $PSScriptRoot 'dev-update-server.ps1')
foreach ($directory in (Join-Path $repo 'dist'), $root) {
    if ((Test-Path -LiteralPath $directory) -and
        ((Get-Item -LiteralPath $directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "本地发布目录不能是链接或联接点：$directory"
    }
}
$null = [IO.Directory]::CreateDirectory($root)
$lock = [IO.File]::Open((Join-Path $root '.dev-update.lock'), 'OpenOrCreate', 'ReadWrite', 'None')

function Read-Manifest {
    if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
        Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    }
}

function Get-BaselinePackage($Release) {
    $name = "$packageStem$($Release.version).$extension"
    if ($name -cnotmatch $pattern) { throw '基线清单的包名无效。' }
    $file = Get-Item -LiteralPath (Join-Path $root $name)
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint -or
        $file.Length -ne $Release.size -or (Get-FileHash -LiteralPath $file.FullName).Hash -ine $Release.sha256) {
        throw '基线包大小或 SHA-256 与清单不一致。'
    }
    $file.FullName
}

function Invoke-Device([string[]]$Arguments) {
    & $Adb -s $serial @Arguments
    if ($LASTEXITCODE -ne 0) { throw "ADB 操作失败：$($Arguments[0])。" }
}

try {
    $prior = Read-Manifest
    if (!$Version -and !$prior) { throw '首次发布请同时指定 -Version 和 -VersionCode。' }
    if ($prior -and !$PSBoundParameters.ContainsKey('MinVersionCode')) { $MinVersionCode = $prior.minVersionCode }
    if ([bool]$Version -ne $PSBoundParameters.ContainsKey('VersionCode')) {
        throw '请同时指定 -Version 和 -VersionCode。'
    }
    if ($Version -and $Bump) { throw '请使用显式版本，或用 -Bump 自动递增。' }

    if ($Platform -eq 'android') {
        if (!$Adb) {
            $command = Get-Command adb.exe -ErrorAction SilentlyContinue
            $Adb = if ($command) { $command.Source } else {
                Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Android\android-sdk\platform-tools\adb.exe'
            }
        }
        if (!(Test-Path -LiteralPath $Adb -PathType Leaf)) { throw '找不到 adb.exe，请用 -Adb 指定完整路径。' }
        $devices = & $Adb devices
        if ($LASTEXITCODE -ne 0) { throw 'adb devices 执行失败。' }
        $connected = @($devices | Where-Object { $_ -match '^\S+\s+(device|unauthorized|offline)\b' })
        if ($connected.Count -ne 1 -or $connected[0] -notmatch '^(\S+)\s+device\b') {
            throw '请连接一台 Android 真机，开启 USB 调试并在手机上接受授权。用 adb devices 确认状态为 device。'
        }
        $serial = $Matches[1]
        $installed = [bool](Invoke-Device @('shell', 'pm', 'list', 'packages', $app) | Where-Object { $_.Trim() -ceq "package:$app" })
        if (!(Test-Path -LiteralPath $SigningStore -PathType Leaf) -and
            (!$env:ESHOP_ANDROID_KEYSTORE -or !$env:ESHOP_ANDROID_KEYALIAS -or !$env:ESHOP_ANDROID_STOREPASS)) {
            throw '请先运行 dev-secrets.ps1 -Set 保存正式签名凭据。'
        }
    } else {
        $installRoot = Join-Path $env:LOCALAPPDATA 'Jieshanghui\ClientAppDev'
        $current = Join-Path $installRoot 'current'
        $exe = Join-Path $current 'ClientApp.exe'
        foreach ($directory in $installRoot, $current, (Join-Path $installRoot 'update')) {
            if ((Test-Path -LiteralPath $directory) -and
                ((Get-Item -LiteralPath $directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Windows 开发版安装目录不能是链接或联接点：$directory"
            }
        }
        $installed = Test-Path -LiteralPath $exe -PathType Leaf
        if (!$installed -and (Test-Path -LiteralPath $current)) {
            throw "Windows 开发版目录 $current 已存在但安装不完整，请先移走该目录。"
        }
    }
    if (!$installed -and $prior) { $baseline = Get-BaselinePackage $prior }

    $settings = Get-UpdateServerSettings $Platform $port $root
    Start-UpdateServer $settings $port
    Write-Host "开发更新服务 $($settings.Base)"
    if ($Platform -eq 'android') { Invoke-Device @('reverse', "tcp:$port", "tcp:$port") }

    if ($prior) {
        $priorArchive = Join-Path $root "version-$Platform-$($prior.version).json"
        if ($prior.version -cmatch '^\d+\.\d+\.\d+(?:\.\d+)?$' -and !(Test-Path -LiteralPath $priorArchive)) {
            [IO.File]::Copy($manifestPath, $priorArchive)
        }
    }

    $publish = @{
        Platform = $Platform
        OutputDir = $root
        DownloadBase = $settings.Base
        UpdateManifestBase = $settings.Base
        DevelopmentBuild = $true
        MinVersionCode = $MinVersionCode
    }
    if ($Platform -eq 'android') {
        $publish.AndroidApplicationId = $app
        $publish.AndroidTestCertificateSha256 = $settings.Pin
        $publish.SigningStore = $SigningStore
    }
    if ($Version) {
        $publish.Version = $Version
        $publish.VersionCode = $VersionCode
    } else { $publish.Bump = 'patch' }

    $buildClock = [Diagnostics.Stopwatch]::StartNew()
    & (Join-Path $PSScriptRoot 'publish-app.ps1') @publish
    $release = Read-Manifest
    Write-Host "发布 $($release.version) ($($release.versionCode))，发布耗时 $([Math]::Round($buildClock.Elapsed.TotalSeconds, 1)) 秒。"

    if (!$installed) {
        if (!$prior) { $baseline = Get-BaselinePackage $release }
        if ($Platform -eq 'android') {
            Invoke-Device @('install', $baseline)
        } else {
            $null = [IO.Directory]::CreateDirectory($installRoot)
            $stage = Join-Path $installRoot "baseline-$([guid]::NewGuid())"
            try {
                [IO.Compression.ZipFile]::ExtractToDirectory($baseline, $stage)
                [IO.Directory]::Move($stage, $current)
            } finally {
                if (Test-Path -LiteralPath $stage -PathType Container) {
                    $resolved = (Resolve-Path -LiteralPath $stage).Path
                    if ($resolved -eq $stage -and (Split-Path -Parent $resolved) -eq $installRoot) {
                        Remove-Item -LiteralPath $resolved -Recurse -Force
                    }
                }
            }
        }
    }

    if ($Platform -eq 'android') {
        $launcher = Invoke-Device @('shell', 'cmd', 'package', 'resolve-activity', '--brief',
            '-a', 'android.intent.action.MAIN', '-c', 'android.intent.category.LAUNCHER', $app) |
            ForEach-Object { $_.Trim() } | Where-Object { $_.StartsWith("$app/") } | Select-Object -Last 1
        if (!$launcher) { throw "找不到 $app 的启动 Activity。" }
        Invoke-Device @('shell', 'am', 'force-stop', $app)
        Invoke-Device @('shell', 'am', 'start', '-n', $launcher)
    } else {
        Get-Process -Name ClientApp -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe | Stop-Process
        Start-Process -FilePath $exe -WorkingDirectory $current
    }

    $archive = Join-Path $root "version-$Platform-$($release.version).json"
    $null = Get-BaselinePackage $release
    if (!(Test-Path -LiteralPath $archive)) { [IO.File]::Copy($manifestPath, $archive) }
    if ($Keep) {
        $files = Get-ChildItem -LiteralPath $root -File | Where-Object {
            $_.Name -cmatch $pattern -and !($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
        } | Sort-Object { [version]($_.BaseName.Substring($packageStem.Length)) } -Descending
        $files | Where-Object Name -CNE "$packageStem$($release.version).$extension" |
            Select-Object -Skip ($Keep - 1) | ForEach-Object {
                $resolved = (Resolve-Path -LiteralPath $_.FullName).Path
                if ((Split-Path -Parent $resolved) -eq $root) {
                    $oldManifest = Join-Path $root "version-$Platform-$($_.BaseName.Substring($packageStem.Length)).json"
                    Remove-Item -LiteralPath $resolved
                    if ((Test-Path -LiteralPath $oldManifest -PathType Leaf) -and
                        !((Get-Item -LiteralPath $oldManifest -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                        Remove-Item -LiteralPath $oldManifest
                    }
                }
            }
    }
    Write-Host "本地发布并启动客户端，共 $([Math]::Round($clock.Elapsed.TotalSeconds, 1)) 秒。"
} finally { $lock.Dispose() }

if ($Watch) {
    if ($Platform -eq 'android') { Invoke-Device @('logcat', '-s', 'EShopUpdate:I') }
    else {
        $log = Join-Path $installRoot 'update\apply.log'
        Write-Host "等待更新日志 $log（Ctrl+C 退出）"
        while (!(Test-Path -LiteralPath $log -PathType Leaf)) { Start-Sleep -Seconds 1 }
        Get-Content -LiteralPath $log -Tail 20 -Wait
    }
}
