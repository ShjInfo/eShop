[CmdletBinding()]
param(
    [ValidateSet('android','windows','both')][string]$Platform = 'android',
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')][string]$Version,
    [ValidateRange(1,65534)][int]$VersionCode,
    [ValidateSet('major','minor','patch','revision')][string]$Bump,
    [string]$SigningStore = (Join-Path $env:LOCALAPPDATA 'Jieshanghui\dev\signing.xml'),
    [switch]$DevelopmentBuild,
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
$loopback = $DownloadBase.Host -eq 'localhost' -and $UpdateManifestBase -and
    $DownloadBase.AbsoluteUri -ceq $UpdateManifestBase.AbsoluteUri
$explicitVersion = $PSBoundParameters.ContainsKey('Version')
$explicitCode = $PSBoundParameters.ContainsKey('VersionCode')
if ($explicitVersion -ne $explicitCode -or (!$explicitVersion -and !$Bump)) {
    throw '请同时指定 -Version 和 -VersionCode，或使用 -Bump。'
}
if ($Bump -and $DownloadBase.Host -ne 'localhost') {
    throw '-Bump 只用于本地更新通道；正式发布请显式指定版本。'
}
if ($DevelopmentBuild -and (!$loopback -or $SkipBuild -or $Platform -eq 'both' -or
    ($Platform -eq 'android' -and !$AndroidTestCertificateSha256))) {
    throw '开发构建只支持本地 Windows 渠道或使用专用证书的 Android 验收包。'
}
$configuration = if ($DevelopmentBuild) { 'Debug' } else { 'Release' }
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
    $previous = [ordered]@{}
    foreach ($target in $platforms) {
        $prior = Join-Path $OutputDir "version-$target.json"
        $legacy = $target -eq 'android' -and !(Test-Path -LiteralPath $prior)
        if ($legacy) { $prior = Join-Path $OutputDir 'version.json' }
        if (Test-Path -LiteralPath $prior) {
            $last = Get-Content -Raw -LiteralPath $prior | ConvertFrom-Json
            $lastCode = if ($legacy -and !$last.PSObject.Properties['versionCode']) { 1 } else { [int]$last.versionCode }
            $previous[$target] = @{ Version = [version]$last.version; Code = $lastCode }
        }
    }

    if (!$explicitVersion) {
        if ($previous.Count -ne @($platforms).Count) { throw '首次发布须显式指定 -Version 和 -VersionCode。' }
        $last = $previous.Values | Select-Object -First 1
        if ($previous.Values | Where-Object { $_.Version -ne $last.Version -or $_.Code -ne $last.Code }) {
            throw '各平台当前版本不同，请显式指定下一版本。'
        }
        $parts = @($last.Version.Major, $last.Version.Minor, $last.Version.Build, [Math]::Max(0, $last.Version.Revision))
        $index = @('major','minor','patch','revision').IndexOf($Bump)
        $parts[$index]++
        for ($i = $index + 1; $i -lt $parts.Count; $i++) { $parts[$i] = 0 }
        $Version = if ($Bump -eq 'revision') { $parts -join '.' } else { $parts[0..2] -join '.' }
        $VersionCode = $last.Code + 1
    }
    $release = [version]$Version
    if ($release.Revision -ge 0 -and $DownloadBase.Host -ne 'localhost') {
        throw '正式更新清单使用三段版本名，以兼容已安装的客户端。'
    }
    if ($release.ToString() -cne $Version -or ($Version.Split('.') | Where-Object { [int]$_ -gt 65534 }) -or
        $VersionCode -gt 65534 -or $MinVersionCode -gt $VersionCode) {
        throw '版本名须为三段或四段，各段及版本代码不得超过 65534，且最低版本代码不能超过本次代码。'
    }
    foreach ($target in $previous.Keys) {
        $last = $previous[$target]
        if ($release -le $last.Version -or $VersionCode -le $last.Code) {
            throw "$target 版本名和版本代码都必须递增。已有 $($last.Version) ($($last.Code))。"
        }
    }
    $fileVersion = "$($release.ToString(3)).$VersionCode"
    $null = [IO.Directory]::CreateDirectory($buildRoot)
    $buildProps = @("-p:EshopVersionName=$Version", "-p:EshopVersionCode=$VersionCode",
        "-p:EshopApiBase=$ApiBase", "-p:EshopIdentityBase=$IdentityBase", "-p:EshopBasketBase=$BasketBase")
    if ($UpdateManifestBase) { $buildProps += "-p:EshopUpdateManifestBase=$($UpdateManifestBase.AbsoluteUri)" }
    if ($DevelopmentBuild) { $buildProps += '-p:EshopUpdateAlwaysCheck=true' }
    $buildProps += "-p:EshopFileVersion=$fileVersion"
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
                $out = Join-Path $buildRoot 'android'
                $map = if ($RuntimeIdentifier -in 'android-x86','android-x64') { 'Google' } else { 'Amap' }
                $androidProps = @("-p:ApplicationId=$AndroidApplicationId")
                if ($AndroidApplicationId -eq 'com.companyname.eshop.updateacceptance') {
                    $androidProps += '-p:ApplicationTitle=街商汇验收'
                }
                if ($DevelopmentBuild) { $androidProps += '-p:EmbedAssembliesIntoApk=true' }
                $savedEnvironment = @{}
                $signing = $null
                try {
                    if (Test-Path -LiteralPath $SigningStore -PathType Leaf) {
                        $signing = Import-Clixml -LiteralPath $SigningStore
                        if ($signing.StorePassword -isnot [securestring] -or $signing.KeyPassword -isnot [securestring] -or
                            !(Test-Path -LiteralPath $signing.Keystore -PathType Leaf) -or !$signing.Alias) {
                            throw '签名文件无效，请以当前 Windows 用户重新运行 dev-secrets.ps1 -Set。'
                        }
                        $values = @{
                            ESHOP_ANDROID_KEYSTORE = $signing.Keystore
                            ESHOP_ANDROID_KEYALIAS = $signing.Alias
                            ESHOP_ANDROID_STOREPASS = [Net.NetworkCredential]::new('', $signing.StorePassword).Password
                            ESHOP_ANDROID_KEYPASS = [Net.NetworkCredential]::new('', $signing.KeyPassword).Password
                        }
                        foreach ($name in $values.Keys) {
                            $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
                            [Environment]::SetEnvironmentVariable($name, $values[$name], 'Process')
                        }
                        $values.Clear()
                        $androidProps += '-p:EshopSigningPasswordFromEnvironment=true'
                    }
                    foreach ($envName in 'ESHOP_ANDROID_KEYSTORE','ESHOP_ANDROID_STOREPASS','ESHOP_ANDROID_KEYALIAS') {
                        if (![Environment]::GetEnvironmentVariable($envName)) {
                            throw "缺少签名配置 $envName，请运行 dev-secrets.ps1 -Set，或配置当前进程签名变量。"
                        }
                    }
                    & dotnet publish $project -c $configuration -f net10.0-android -o $out @buildProps @androidProps "--disable-build-servers" "-p:RuntimeIdentifier=$RuntimeIdentifier" "-p:RuntimeIdentifiers=$RuntimeIdentifier" "-p:MapProvider=$map" "-p:AndroidSdkDirectory=$AndroidSdkDirectory" -p:AndroidPackageFormats=apk
                    if ($LASTEXITCODE -ne 0) { throw 'Android 发布构建失败。' }
                } finally {
                    foreach ($name in $savedEnvironment.Keys) {
                        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
                    }
                    if ($signing) {
                        if ($signing.StorePassword -is [securestring]) { $signing.StorePassword.Dispose() }
                        if ($signing.KeyPassword -is [securestring]) { $signing.KeyPassword.Dispose() }
                    }
                }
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
            if ($DevelopmentBuild -and $previous.Contains('android')) {
                $priorApk = Join-Path $OutputDir "clientapp-$($previous['android'].Version).apk"
                if (Test-Path -LiteralPath $priorApk -PathType Leaf) {
                    $priorSignature = & $java -jar (Join-Path $tools.FullName 'lib\apksigner.jar') verify --print-certs $priorApk
                    if ($LASTEXITCODE -ne 0) { throw '上版 APK 签名验证失败。' }
                    $priorDigests = @($priorSignature -match 'certificate SHA-256 digest:')
                    $newDigests = @($signature -match 'certificate SHA-256 digest:')
                    if (!$priorDigests -or (Compare-Object $priorDigests $newDigests)) {
                        throw '新 APK 的签名与上版不同，请检查正式 keystore 和别名。'
                    }
                }
            }
            $packages[$target] = @{ Path = (Resolve-Path -LiteralPath $AndroidApk).Path; Name = "clientapp-$Version.apk"; UrlKey = 'apkUrl' }
        } else {
            if (!$SkipBuild) {
                $WindowsPublishDir = Join-Path $buildRoot 'windows'
                $windowsProps = @()
                if ($DevelopmentBuild) { $windowsProps += '-p:UseMonoRuntime=false', '-p:AutoStartLocalBackend=false' }
                & dotnet publish $project -c $configuration -f net10.0-windows10.0.19041.0 -r win-x64 -o $WindowsPublishDir @buildProps @windowsProps -p:WindowsAppSDKSelfContained=true --self-contained true
                if ($LASTEXITCODE -ne 0) { throw 'Windows 发布构建失败。' }
            }
            if (!$WindowsPublishDir) { throw '-SkipBuild 需指定 -WindowsPublishDir。' }
            $exe = Get-Item -LiteralPath (Join-Path $WindowsPublishDir 'ClientApp.exe')
            if ([version]$exe.VersionInfo.FileVersion -ne [version]$fileVersion -or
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
