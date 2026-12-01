[CmdletBinding()]
param(
    [switch]$Stop,
    [string]$GatewayDll = 'E:\Codex\artifacts\pos-customer-checkout-build\bin\MockPay\debug\MockPay.dll'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'src\PlatformAdmin.API\PlatformAdmin.API.csproj'
$secretFile = Join-Path $env:APPDATA 'Microsoft\UserSecrets\eshop-platform-ai-local\secrets.json'
$stateFile = Join-Path $env:LOCALAPPDATA 'Jieshanghui\dev\mockpay-session.xml'
$keys = @('Payments:Gateway:BaseUrl','StockPayments:ShopSecret','RefundCallbacks:ShopSecret','RefundCallbacks:RequireEventEnvelope')
function Get-ValueHash([string]$value) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($value))) } finally { $sha.Dispose() }
}
$current = @{}
if (Test-Path -LiteralPath $secretFile) {
    $json = Get-Content -LiteralPath $secretFile -Raw | ConvertFrom-Json
    foreach ($entry in $json.PSObject.Properties) { $current[$entry.Name] = $entry.Value }
}
if ($Stop) {
    if (!(Test-Path -LiteralPath $stateFile)) { throw 'No local MockPay session to restore.' }
    $session = Import-Clixml -LiteralPath $stateFile
    if (!$session.Active) { Write-Host 'MockPay settings already restored.'; return }
    foreach ($key in $keys) {
        if ((Get-ValueHash $current[$key]) -ne $session.Hashes[$key]) { throw 'Payment settings changed; refusing automatic restore.' }
    }
    $gatewayProcess = Get-CimInstance Win32_Process -Filter "ProcessId=$($session.ProcessId)"
    if ($gatewayProcess -and $gatewayProcess.Name -eq 'dotnet.exe' -and $gatewayProcess.CommandLine.Contains($session.GatewayDll)) {
        Stop-Process -Id $session.ProcessId
    }
    foreach ($key in $keys) {
        & dotnet user-secrets remove $key --project $project | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not restore local payment settings.' }
    }
    $session.Active = $false
    $session | Export-Clixml -LiteralPath $stateFile
    Write-Host 'Stopped local MockPay and restored payment settings. Restart local platform-admin-api.'
    return
}
if (!(Test-Path -LiteralPath $GatewayDll -PathType Leaf)) { throw 'Build tools/MockPay first, or pass -GatewayDll.' }
foreach ($key in $keys) { if ($current.ContainsKey($key)) { throw 'Existing payment settings found; refusing to overwrite.' } }
$listener = New-Object System.Net.Sockets.TcpListener([Net.IPAddress]::Loopback,5680)
try { $listener.Start() } finally { $listener.Stop() }
$secretBytes = New-Object byte[] 32
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($secretBytes) } finally { $rng.Dispose() }
$secret = ([BitConverter]::ToString($secretBytes)).Replace('-','')
$values = @{'Payments:Gateway:BaseUrl'='http://127.0.0.1:5680';'StockPayments:ShopSecret'=$secret;'RefundCallbacks:ShopSecret'=$secret;'RefundCallbacks:RequireEventEnvelope'='true'}
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$start.Arguments = '"' + (Resolve-Path -LiteralPath $GatewayDll).Path + '"'
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WorkingDirectory = $repo
foreach ($environmentKey in @($start.EnvironmentVariables.Keys)) {
    if ($environmentKey -like 'MockPay__*') { $start.EnvironmentVariables.Remove($environmentKey) }
}
$start.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = 'Development'
$start.EnvironmentVariables['DOTNET_ENVIRONMENT'] = 'Development'
$start.EnvironmentVariables['MockPay__BaseUrl'] = 'http://127.0.0.1:5680'
$start.EnvironmentVariables['MockPay__CallbackOrigin'] = 'http://127.0.0.1:50858'
$start.EnvironmentVariables['MockPay__Shops__1'] = $secret
$gateway = [Diagnostics.Process]::Start($start)
try {
    $ready = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        if ($gateway.HasExited) { throw 'MockPay exited before becoming ready.' }
        try { $ready = (Invoke-WebRequest 'http://127.0.0.1:5680/admin' -UseBasicParsing -TimeoutSec 1).StatusCode -eq 200 } catch { }
        if ($ready) { break }
        Start-Sleep -Milliseconds 300
    }
    if (!$ready) { throw 'Local MockPay did not become ready.' }
    $values | ConvertTo-Json -Compress | & dotnet user-secrets set --project $project | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not save local payment settings.' }
    $stateDirectory = Split-Path $stateFile -Parent
    [IO.Directory]::CreateDirectory($stateDirectory) | Out-Null
    # Store fingerprints only; never duplicate the generated secret in session metadata.
    $hashes = @{}
    foreach ($key in $keys) { $hashes[$key] = Get-ValueHash $values[$key] }
    $session = [pscustomobject]@{Active=$true;ProcessId=$gateway.Id;GatewayDll=(Resolve-Path -LiteralPath $GatewayDll).Path;Hashes=$hashes}
    $session | Export-Clixml -LiteralPath $stateFile
    Write-Host 'Local simulated payment ready: http://127.0.0.1:5680/admin (shop 1 only; no real money).'
    Write-Host 'Restart local platform-admin-api before checkout. Run this script -Stop after acceptance, then restart the API again.'
} catch {
    if (!$gateway.HasExited) { $gateway.Kill() }
    throw
} finally { $secret = $null; $secretBytes = $null; $values = $null }
