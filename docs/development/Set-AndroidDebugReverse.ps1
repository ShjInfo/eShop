param(
    [Parameter(Mandatory)]
    [string] $AdbPath,
    [string] $AdbTarget
)

$ErrorActionPreference = 'Stop'

# Resolve the same device that the Android SDK will deploy to. With no
# selector, ADB only resolves a device when the choice is unambiguous.
$selector = @()
$AdbTarget = "$AdbTarget".Trim()
if ($AdbTarget -eq '-e') {
    return
}
if ($AdbTarget -eq '-d') {
    $selector = @('-d')
} elseif ($AdbTarget -match '^(-[st])\s+"?([^"\s]+)"?$') {
    $selector = @($Matches[1], $Matches[2])
} elseif ($AdbTarget) {
    throw "Unrecognized Android deployment selector: $AdbTarget"
}

$serial = & $AdbPath @selector get-serialno
if ($LASTEXITCODE -ne 0 -or -not $serial -or $serial -eq 'unknown') {
    throw 'ADB could not resolve the deployment device. Check the selected device and USB debugging authorization.'
}
if ($serial -like 'emulator-*') {
    return
}

# Identity HTTPS, catalog/orders gateway, and Basket gRPC.
foreach ($port in 5243, 11632, 5221) {
    $endpoint = "tcp:$port"
    & $AdbPath -s $serial reverse $endpoint $endpoint | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "ADB reverse failed for $endpoint on $serial."
    }
}
Write-Output "ADB reverse configured on ${serial}: 5243, 11632, 5221."
