[CmdletBinding()]
param([string]$OutputPath,[string]$PostgresArchive)
$ErrorActionPreference='Stop'
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if(-not $OutputPath){$OutputPath=Join-Path $repo 'artifacts/bin/PlatformAdmin.API/debug/selfhosting/postgres-win-x64-v2.1.0'}
$OutputPath=[IO.Path]::GetFullPath($OutputPath)
$cache=Join-Path $repo '.codex/downloads'
New-Item -ItemType Directory -Path $OutputPath,$cache -Force | Out-Null
if(-not $PostgresArchive){$PostgresArchive=Join-Path $cache 'postgresql-18.6-windows-x64.zip'}
if(-not (Test-Path -LiteralPath $PostgresArchive)){
    Invoke-WebRequest -Uri 'https://get.enterprisedb.com/postgresql/postgresql-18.6-5-windows-x64-binaries.zip' -OutFile $PostgresArchive -UseBasicParsing
}
$expected='E2246BA91D22345BC3D017586C09EDE52D9DF180B1EEB480F050445F1CAD84E2'
if((Get-FileHash -LiteralPath $PostgresArchive -Algorithm SHA256).Hash -ne $expected){throw 'PostgreSQL archive checksum differs from the pinned EDB 18.6-5 build.'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::OpenRead($PostgresArchive)
$pgRoot=Join-Path $OutputPath 'postgres'
try {
    foreach($entry in $archive.Entries){
        if($entry.FullName -notmatch '^pgsql/(bin/|lib/|share/|server_license.txt$|commandlinetools_3rd_party_licenses.txt$)'){continue}
        $relative=$entry.FullName.Substring(6)
        $destination=[IO.Path]::GetFullPath((Join-Path $pgRoot $relative))
        if(-not $destination.StartsWith($pgRoot+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Archive entry escapes PostgreSQL bundle.'}
        if(-not $entry.Name){[IO.Directory]::CreateDirectory($destination)|Out-Null;continue}
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))|Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$destination,$true)
    }
}finally{$archive.Dispose()}
'18.6' | Set-Content -LiteralPath (Join-Path $pgRoot 'VERSION') -Encoding ASCII
$redist=Join-Path $cache 'vc_redist.x64.exe'
if(-not (Test-Path -LiteralPath $redist)){Invoke-WebRequest -Uri 'https://aka.ms/vs/17/release/vc_redist.x64.exe' -OutFile $redist -UseBasicParsing}
$signature=Get-AuthenticodeSignature -LiteralPath $redist
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,'){throw 'The Microsoft runtime publisher signature is invalid.'}
Copy-Item -LiteralPath $redist -Destination (Join-Path $pgRoot 'vc_redist.x64.exe') -Force
& dotnet publish (Join-Path $repo 'src/ShopHost.Runtime/ShopHost.Runtime.csproj') -c Release -r win-x64 --self-contained true -o (Join-Path $OutputPath 'runtime')
if($LASTEXITCODE -ne 0){throw 'PostgreSQL shop runtime publish failed.'}
& dotnet publish (Join-Path $repo 'src/ShopHost.Agent/ShopHost.Agent.csproj') -c Release -r win-x64 --self-contained true -o (Join-Path $OutputPath 'agent')
if($LASTEXITCODE -ne 0){throw 'Proxy agent publish failed.'}
foreach($name in @('Install.ps1','Install.cmd','README.txt')){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $OutputPath -Force}
Write-Host ('PostgreSQL bundle ready: '+$OutputPath)
