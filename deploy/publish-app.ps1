[CmdletBinding()]
param(
    [ValidateSet('android','windows','both')][string]$Platform = 'android',
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidateRange(1,65534)][int]$VersionCode,
    [ValidateRange(1,65534)][int]$MinVersionCode = 1,
    [string]$Notes = '',
    [string]$OutputDir,
    [string]$RuntimeIdentifier = 'android-arm64',
    [ValidatePattern('^com\.companyname\.eshop(?:\.[a-z][a-z0-9_]*)*$')]
    [string]$AndroidApplicationId = 'com.companyname.eshop',
    [string]$AndroidApk,
    [string]$WindowsPublishDir,
    [string]$AndroidSdkDirectory,
    [string]$JavaSdkDirectory,
    [uri]$DownloadBase = 'https://jieshanghui.cn/download/',
    [uri]$UpdateManifestBase,
    [string]$AndroidTestCertificateSha256,
    [string]$ApiBase = 'https://m.jieshanghui.cn',
    [string]$IdentityBase = 'https://jieshanghui.cn/identity',
    [string]$BasketBase = 'https://grpc.jieshanghui.cn',
    [switch]$SkipBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\ClientApp\ClientApp.csproj'
if (!$OutputDir) { $OutputDir = Join-Path $repo 'dist\download' }
$OutputDir = [IO.Path]::GetFullPath($OutputDir)
foreach ($base in @($DownloadBase, $UpdateManifestBase)) {
    if ($null -eq $base) { continue }
    if (!$base.IsAbsoluteUri -or $base.Scheme -ne 'https' -or !$base.Host -or
        !$base.AbsolutePath.EndsWith('/') -or $base.Query -or $base.Fragment -or $base.UserInfo) {
        throw 'DownloadBase 和 UpdateManifestBase 必须是 HTTPS 目录地址。'
    }
}
if (!$DownloadBase) { throw 'DownloadBase 不能为空。' }
if ($SkipBuild -and $UpdateManifestBase) { throw 'UpdateManifestBase 是构建属性，不能与 -SkipBuild 一起使用。' }
if ($AndroidTestCertificateSha256 -and
    ($SkipBuild -or $Platform -ne 'android' -or $AndroidApplicationId -ne 'com.companyname.eshop.updateacceptance' -or
     $AndroidTestCertificateSha256 -notmatch '^[a-fA-F0-9]{64}$' -or !$UpdateManifestBase -or
     $DownloadBase.Host -ne 'localhost' -or $UpdateManifestBase.Host -ne 'localhost' -or
     $DownloadBase.Port -ne $UpdateManifestBase.Port)) {
    throw '专用证书仅用于独立验收包和同一 localhost HTTPS 端口。'
}
$release = [version]$Version
if ($release.ToString() -cne $Version -or ($Version.Split('.') | Where-Object { [int]$_ -gt 65534 })) {
    throw '版本名须为 major.minor.patch，各段不超过 65534。'
}
if ($MinVersionCode -gt $VersionCode) { throw '最低版本代码不能超过本次发布代码。' }
$platforms = if ($Platform -eq 'both') { 'android','windows' } else { $Platform }
$null = [IO.Directory]::CreateDirectory($OutputDir)
$lock = [IO.File]::Open((Join-Path $OutputDir '.publish.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
$buildRoot = Join-Path ([IO.Path]::GetTempPath()) "eshop-publish-$([guid]::NewGuid())"

function Write-Manifest($name, $manifest) {
    $target = Join-Path $OutputDir $name
    $temporary = "$target.$([guid]::NewGuid()).tmp"
    try {
        [IO.File]::WriteAllText($temporary, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
        if ([IO.File]::Exists($target)) { [IO.File]::Replace($temporary, $target, "$temporary.bak") }
        else { [IO.File]::Move($temporary, $target) }
    } finally {
        [IO.File]::Delete($temporary)
        [IO.File]::Delete("$temporary.bak")
    }
}

try {
    foreach ($target in $platforms) {
        $prior = Join-Path $OutputDir "version-$target.json"
        $legacy = $target -eq 'android' -and !(Test-Path -LiteralPath $prior)
        if ($legacy) { $prior = Join-Path $OutputDir 'version.json' }
        if (Test-Path -LiteralPath $prior) {
            $last = Get-Content -Raw -LiteralPath $prior | ConvertFrom-Json
            $lastCode = if ($legacy -and !$last.PSObject.Properties['versionCode']) { 1 } else { [int]$last.versionCode }
            if ($release -le [version]$last.version -or $VersionCode -le $lastCode) {
                throw "$target 版本名和版本代码都必须递增。已有 $($last.version) ($lastCode)。"
            }
        }
    }
    $null = [IO.Directory]::CreateDirectory($buildRoot)
    $buildProps = @("-p:EshopVersionName=$Version", "-p:EshopVersionCode=$VersionCode",
        "-p:EshopApiBase=$ApiBase", "-p:EshopIdentityBase=$IdentityBase", "-p:EshopBasketBase=$BasketBase")
    if ($UpdateManifestBase) { $buildProps += "-p:EshopUpdateManifestBase=$($UpdateManifestBase.AbsoluteUri)" }
    if ($AndroidTestCertificateSha256) { $buildProps += "-p:EshopAndroidTestCertificateSha256=$AndroidTestCertificateSha256" }
    $packages = @{}
    foreach ($target in $platforms) {
        if ($target -eq 'android') {
            if (!$AndroidSdkDirectory) {
                $x86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
                $AndroidSdkDirectory = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT,
                    (Join-Path $env:LOCALAPPDATA 'Android\Sdk'), (Join-Path $x86 'Android\android-sdk')) |
                    Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'build-tools')) } | Select-Object -First 1
            }
            if (!$AndroidSdkDirectory) { throw '请指定 -AndroidSdkDirectory。' }
            if (!$SkipBuild) {
                foreach ($envName in 'ESHOP_ANDROID_KEYSTORE','ESHOP_ANDROID_STOREPASS','ESHOP_ANDROID_KEYALIAS') {
                    if (![Environment]::GetEnvironmentVariable($envName)) { throw "缺少签名环境变量 $envName。" }
                }
                $out = Join-Path $buildRoot 'android'
                $map = if ($RuntimeIdentifier -in 'android-x86','android-x64') { 'Google' } else { 'Amap' }
                $androidProps = @("-p:ApplicationId=$AndroidApplicationId")
                if ($AndroidApplicationId -eq 'com.companyname.eshop.updateacceptance') {
                    $androidProps += '-p:ApplicationTitle=街商汇验收'
                }
                & dotnet publish $project -c Release -f net10.0-android -o $out @buildProps @androidProps "-p:RuntimeIdentifier=$RuntimeIdentifier" "-p:RuntimeIdentifiers=$RuntimeIdentifier" "-p:MapProvider=$map" "-p:AndroidSdkDirectory=$AndroidSdkDirectory" -p:AndroidPackageFormats=apk
                if ($LASTEXITCODE -ne 0) { throw 'Android 发布构建失败。' }
                $AndroidApk = Join-Path $out "$AndroidApplicationId-Signed.apk"
            }
            if (!$AndroidApk -or !(Test-Path -LiteralPath $AndroidApk -PathType Leaf)) { throw '缺少签名 APK；-SkipBuild 需指定 -AndroidApk。' }
            $tools = Get-ChildItem -LiteralPath (Join-Path $AndroidSdkDirectory 'build-tools') -Directory |
                Where-Object { (Test-Path (Join-Path $_.FullName 'aapt.exe')) -and (Test-Path (Join-Path $_.FullName 'lib\apksigner.jar')) } |
                Sort-Object Name -Descending | Select-Object -First 1
            if (!$tools) { throw '找不到 aapt 和 apksigner。' }
            $metadata = & (Join-Path $tools.FullName 'aapt.exe') dump badging $AndroidApk
            if ($LASTEXITCODE -ne 0 -or !($metadata -cmatch "^package: name='$([regex]::Escape($AndroidApplicationId))' versionCode='$VersionCode' versionName='$([regex]::Escape($Version))'")) {
                throw 'APK 包名、版本名称或版本代码与清单不符。'
            }
            if (!$JavaSdkDirectory) { $JavaSdkDirectory = $env:JAVA_HOME }
            if (!$JavaSdkDirectory) {
                $bundledJava = Join-Path $env:ProgramFiles 'Android\openjdk'
                $JavaSdkDirectory = Get-ChildItem -LiteralPath $bundledJava -Directory -ErrorAction SilentlyContinue |
                    Where-Object { Test-Path (Join-Path $_.FullName 'bin\java.exe') } |
                    Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
            }
            $java = if ($JavaSdkDirectory) { Join-Path $JavaSdkDirectory 'bin\java.exe' }
                else { Get-Command java.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source }
            if (!$java -or !(Test-Path -LiteralPath $java)) { throw '找不到 Java，请指定 -JavaSdkDirectory。' }
            $signature = & $java -jar (Join-Path $tools.FullName 'lib\apksigner.jar') verify --print-certs $AndroidApk
            if ($LASTEXITCODE -ne 0 -or !($signature -match 'certificate SHA-256 digest:')) { throw 'APK 签名验证失败。' }
            if ($signature -match 'certificate DN:.*CN=Android Debug') { throw '调试签名不能用于发版。' }
            $packages[$target] = @{ Path = (Resolve-Path -LiteralPath $AndroidApk).Path; Name = "clientapp-$Version.apk"; UrlKey = 'apkUrl' }
        } else {
            if (!$SkipBuild) {
                $WindowsPublishDir = Join-Path $buildRoot 'windows'
                & dotnet publish $project -c Release -f net10.0-windows10.0.19041.0 -r win-x64 -o $WindowsPublishDir @buildProps -p:WindowsAppSDKSelfContained=true --self-contained true
                if ($LASTEXITCODE -ne 0) { throw 'Windows 发布构建失败。' }
            }
            if (!$WindowsPublishDir) { throw '-SkipBuild 需指定 -WindowsPublishDir。' }
            $exe = Get-Item -LiteralPath (Join-Path $WindowsPublishDir 'ClientApp.exe')
            if ([version]$exe.VersionInfo.FileVersion -ne [version]"$Version.$VersionCode" -or
                !(Test-Path -LiteralPath (Join-Path $WindowsPublishDir 'ClientApp.dll'))) {
                throw 'Windows 发布目录不完整，或 exe 的 FileVersion 与清单不符。'
            }
            $fileName = "clientapp-win-$Version.zip"
            $zip = Join-Path $buildRoot $fileName
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::CreateFromDirectory($WindowsPublishDir, $zip)
            $packages[$target] = @{ Path = $zip; Name = $fileName; UrlKey = 'zipUrl' }
        }
    }

    foreach ($target in $platforms) {
        $package = $packages[$target]
        $dest = Join-Path $OutputDir $package.Name
        $package.Hash = (Get-FileHash -LiteralPath $package.Path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ((Test-Path -LiteralPath $dest) -and (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash -ine $package.Hash) {
            throw "版本包同名但内容不同：$dest"
        }
    }
    foreach ($target in $platforms) {
        $package = $packages[$target]
        $dest = Join-Path $OutputDir $package.Name
        $temporary = "$dest.$([guid]::NewGuid()).tmp"
        try {
            if (!(Test-Path -LiteralPath $dest)) {
                [IO.File]::Copy($package.Path, $temporary)
                [IO.File]::Move($temporary, $dest)
            }
        } finally { [IO.File]::Delete($temporary) }
        $manifest = [ordered]@{
            version = $Version; versionCode = $VersionCode; minVersionCode = $MinVersionCode
            size = (Get-Item -LiteralPath $dest).Length
            sha256 = $package.Hash
            publishedAt = (Get-Date).ToString('yyyy-MM-dd'); notes = $Notes
        }
        $manifest[$package.UrlKey] = [uri]::new($DownloadBase, $package.Name).AbsoluteUri
        Write-Manifest "version-$target.json" $manifest
        if ($target -eq 'android') {
            Copy-Item -LiteralPath $dest -Destination (Join-Path $OutputDir 'clientapp-latest.apk') -Force
            $manifest['file'] = $package.Name
            $manifest['latest'] = 'clientapp-latest.apk'
            Write-Manifest 'version.json' $manifest
        }
        $manifest | ConvertTo-Json
    }
    Copy-Item -LiteralPath (Join-Path $repo 'map-mall\download\index.html') -Destination $OutputDir -Force
    Write-Host "发布文件已生成：$OutputDir"
} finally {
    $lock.Dispose()
    if (Test-Path -LiteralPath $buildRoot) {
        $resolved = (Resolve-Path -LiteralPath $buildRoot).Path
        if ($resolved -eq $buildRoot -and [IO.Path]::GetFileName($resolved) -like 'eshop-publish-*') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
