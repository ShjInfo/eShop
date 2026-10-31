[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [string]$Server = 'localhost',

    [Parameter(Mandatory)]
    [ValidateRange(1, 2147483647)]
    [int]$GlobalShopId,

    [Parameter(Mandatory)]
    [ValidateRange(1, 2147483647)]
    [int]$PlatformStoreId,

    [Guid]$ShopInstanceKey = [Guid]::NewGuid(),

    [Parameter(Mandatory)]
    [Guid]$OwnerGlobalPersonId,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$OwnerUsername,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$ShopName,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$PlatformBaseUrl,

    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{2,40}$')]
    [string]$DatabasePrefix = 'wjzc_shop'
)

$ErrorActionPreference = 'Stop'

function ConvertTo-SqlCmdLiteralValue {
    param(
        [Parameter(Mandatory)]
        [string]$Value,
        [Parameter(Mandatory)]
        [string]$ParameterName
    )

    if ($Value.Contains("`r") -or $Value.Contains("`n") -or $Value.Contains('$(')) {
        throw "$ParameterName contains a value that cannot be passed safely to SQLCMD."
    }

    return $Value.Replace("'", "''")
}

if ($ShopInstanceKey -eq [Guid]::Empty) {
    throw 'ShopInstanceKey must not be the empty GUID.'
}

if ($OwnerGlobalPersonId -eq [Guid]::Empty) {
    throw 'OwnerGlobalPersonId must not be the empty GUID.'
}

$ShopDatabaseName = '{0}_{1:D10}' -f $DatabasePrefix, $GlobalShopId
if ($ShopDatabaseName -notmatch '^[A-Za-z][A-Za-z0-9_]{2,62}$') {
    throw "Generated database name is invalid: $ShopDatabaseName"
}

$platformUri = $null
if (-not [Uri]::TryCreate($PlatformBaseUrl, [UriKind]::Absolute, [ref]$platformUri) -or
    $platformUri.Scheme -notin @('http', 'https')) {
    throw 'PlatformBaseUrl must be an absolute HTTP or HTTPS URL.'
}

$sqlcmd = (Get-Command sqlcmd -ErrorAction Stop).Source
$createScript = Join-Path $PSScriptRoot 'Create-ShopDatabase.sql'
if (-not (Test-Path -LiteralPath $createScript -PathType Leaf)) {
    throw "Database creation script not found: $createScript"
}

$escapedShopName = ConvertTo-SqlCmdLiteralValue -Value $ShopName -ParameterName 'ShopName'
$escapedOwnerUsername = ConvertTo-SqlCmdLiteralValue -Value $OwnerUsername -ParameterName 'OwnerUsername'
$escapedPlatformBaseUrl = ConvertTo-SqlCmdLiteralValue -Value $PlatformBaseUrl.TrimEnd('/') -ParameterName 'PlatformBaseUrl'

$existingDatabase = & $sqlcmd -S $Server -d master -E -b -h -1 -W `
    -Q "SET NOCOUNT ON; SELECT DB_ID(N'$ShopDatabaseName');"
if ($LASTEXITCODE -ne 0) {
    throw "Could not inspect SQL Server '$Server'. SQLCMD exited with code $LASTEXITCODE."
}
if (($existingDatabase | Out-String).Trim() -notin @('', 'NULL')) {
    throw "Database '$ShopDatabaseName' already exists on '$Server'. It will not be overwritten."
}

$sqlcmdArguments = @(
    '-S', $Server,
    '-d', 'master',
    '-E',
    '-b',
    '-f', '65001',
    '-i', $createScript,
    '-v',
    "ShopDatabaseName=`"$ShopDatabaseName`"",
    "GlobalShopId=`"$GlobalShopId`"",
    "PlatformStoreId=`"$PlatformStoreId`"",
    "ShopInstanceKey=`"$($ShopInstanceKey.ToString('D'))`"",
    "OwnerGlobalPersonId=`"$($OwnerGlobalPersonId.ToString('D'))`"",
    "OwnerUsername=`"$escapedOwnerUsername`"",
    "ShopName=`"$escapedShopName`"",
    "PlatformBaseUrl=`"$escapedPlatformBaseUrl`""
)

if (-not $PSCmdlet.ShouldProcess("$Server/$ShopDatabaseName", 'Create isolated shop database')) {
    return
}

& $sqlcmd @sqlcmdArguments
if ($LASTEXITCODE -ne 0) {
    throw "Shop database creation failed with exit code $LASTEXITCODE. The database may exist without a completed schema and must be inspected manually."
}

$requiredTables = @(
    'DatabaseVersion', 'ShopInstance', 'Customer', 'Category', 'Product',
    'ImageAsset', 'ShopOrder', 'ShopOrderItem', 'WalletAccount',
    'WalletTransaction', 'PaymentAllocationMirror', 'CashCollection',
    'SettlementMirror', 'InboxMessage', 'OutboxMessage'
)
$requiredTableValues = ($requiredTables | ForEach-Object { "(N'$($_.Replace("'", "''"))')" }) -join ','
$verificationQuery = @"
SET NOCOUNT ON;
IF DB_ID(N'$ShopDatabaseName') IS NULL THROW 51220, 'Created database was not found.', 1;
DECLARE @Missing int;
SELECT @Missing = COUNT(*) FROM (VALUES $requiredTableValues) required(Name)
WHERE OBJECT_ID(N'dbo.' + required.Name, N'U') IS NULL;
IF @Missing <> 0 THROW 51221, 'One or more required shop tables are missing.', 1;
IF NOT EXISTS (
    SELECT 1 FROM dbo.ShopInstance
    WHERE Id = 1
      AND ShopInstanceKey = CONVERT(uniqueidentifier, N'$($ShopInstanceKey.ToString('D'))')
      AND GlobalShopId = $GlobalShopId
      AND PlatformStoreId = $PlatformStoreId
      AND OwnerGlobalPersonId = CONVERT(uniqueidentifier, N'$($OwnerGlobalPersonId.ToString('D'))'))
    THROW 51222, 'ShopInstance verification failed.', 1;
SELECT DB_NAME() AS DatabaseName, ShopInstanceKey, GlobalShopId, PlatformStoreId, OwnerGlobalPersonId, Name
FROM dbo.ShopInstance WHERE Id = 1;
"@

& $sqlcmd -S $Server -d $ShopDatabaseName -E -b -Q $verificationQuery
if ($LASTEXITCODE -ne 0) {
    throw "Database '$ShopDatabaseName' was created, but post-creation verification failed."
}

Write-Host "Created and verified shop database: $Server/$ShopDatabaseName"
Write-Host "Shop instance key: $($ShopInstanceKey.ToString('D'))"
