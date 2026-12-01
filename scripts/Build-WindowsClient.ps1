#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$ApiBase,
    [string]$IdentityBase,
    [string]$BasketBase,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
# Keep runnable output outside a checkout that may inherit a Low mandatory label.
# This changes build output only; MAUI's application ID and all user data stay unchanged.
$buildRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Jieshanghui\ClientAppDev'
$output = Join-Path $buildRoot "windows-$($Configuration.ToLowerInvariant())"
$artifacts = Join-Path $buildRoot 'artifacts'
$arguments = @('build', (Join-Path $repository 'src\ClientApp\ClientApp.csproj'),
    '-c', $Configuration, '-f', 'net10.0-windows10.0.19041.0',
    '-p:TargetFrameworks=net10.0-windows10.0.19041.0', '-p:RuntimeIdentifier=win-x64',
    '--artifacts-path', $artifacts, "-p:OutputPath=$output/", '-v:minimal')
if ($NoRestore) { $arguments += '--no-restore' }
foreach ($endpoint in @(@('EshopApiBase', $ApiBase), @('EshopIdentityBase', $IdentityBase), @('EshopBasketBase', $BasketBase))) {
    if ($endpoint[1]) { $arguments += "-p:$($endpoint[0])=$($endpoint[1])" }
}

& dotnet @arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output "Windows executable: $(Join-Path $output 'ClientApp.exe')"
Write-Output 'Close the previous client normally, then open this executable. Existing POS data remains in the same user directory.'
