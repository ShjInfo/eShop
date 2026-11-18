[CmdletBinding(DefaultParameterSetName = 'Show')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Set')][switch]$Set,
    [Parameter(ParameterSetName = 'Show')][switch]$Show,
    [Parameter(Mandatory, ParameterSetName = 'Clear')][switch]$Clear
)
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT') { throw '签名凭据需要 Windows DPAPI。' }
$path = Join-Path $env:LOCALAPPDATA 'Jieshanghui\dev\signing.xml'

if ($Clear) {
    [IO.File]::Delete($path)
    Write-Host '本机签名凭据已清除。'
    return
}

if (!$Set) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw '尚未配置签名凭据，请运行 dev-secrets.ps1 -Set。' }
    Import-Clixml -LiteralPath $path | Select-Object Keystore, Alias
    return
}

$keystore = Get-Item -LiteralPath ((Read-Host 'Keystore 文件路径').Trim().Trim('"'))
if ($keystore.PSIsContainer) { throw 'Keystore 路径必须指向文件。' }
$alias = (Read-Host 'Key alias').Trim()
if (!$alias) { throw 'Key alias 不能为空。' }
$storePassword = Read-Host 'Keystore 口令' -AsSecureString
$keyPassword = Read-Host 'Key 口令（与 Keystore 相同则直接回车）' -AsSecureString
$temporary = "$path.$([guid]::NewGuid()).tmp"
try {
    if (!$storePassword.Length) { throw 'Keystore 口令不能为空。' }
    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $path))
    [pscustomobject]@{
        Keystore = $keystore.FullName
        Alias = $alias
        StorePassword = $storePassword
        KeyPassword = if ($keyPassword.Length) { $keyPassword } else { $storePassword }
    } | Export-Clixml -LiteralPath $temporary
    if ([IO.File]::Exists($path)) { [IO.File]::Replace($temporary, $path, $null) }
    else { [IO.File]::Move($temporary, $path) }
    Write-Host "签名凭据已保存到 $path"
} finally {
    $storePassword.Dispose()
    $keyPassword.Dispose()
    [IO.File]::Delete($temporary)
}
