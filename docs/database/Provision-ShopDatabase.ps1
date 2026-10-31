[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [string]$Server = 'localhost',
    [string]$PlatformDatabaseName = 'wjzc',

    [Parameter(Mandatory)]
    [ValidateRange(1, 2147483647)]
    [int]$GlobalShopId,

    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{2,40}$')]
    [string]$DatabasePrefix = 'wjzc_shop',

    [string]$PlatformBaseUrl,

    [string]$ObjectStorageRoot = (Join-Path (Split-Path $PSScriptRoot -Parent | Split-Path -Parent) 'artifacts\shop-object-storage'),

    [switch]$Resume
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Data.SqlClient
Add-Type -AssemblyName System.Drawing.Common

function New-ConnectionString {
    param([Parameter(Mandatory)][string]$Database)

    $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
    $builder['Data Source'] = $Server
    $builder['Initial Catalog'] = $Database
    $builder['Integrated Security'] = $true
    $builder['Encrypt'] = $false
    $builder['TrustServerCertificate'] = $true
    $builder['Application Name'] = 'eShop Shop Provisioner'
    return $builder.ConnectionString
}

function Invoke-ScalarQuery {
    param(
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][string]$CommandText,
        [hashtable]$Parameters = @{}
    )

    $connection = [System.Data.SqlClient.SqlConnection]::new((New-ConnectionString -Database $Database))
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        $command.CommandText = $CommandText
        foreach ($entry in $Parameters.GetEnumerator()) {
            [void]$command.Parameters.AddWithValue($entry.Key, $entry.Value)
        }
        return $command.ExecuteScalar()
    }
    finally {
        $connection.Dispose()
    }
}

function Invoke-NonQuery {
    param(
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][string]$CommandText,
        [hashtable]$Parameters = @{}
    )

    $connection = [System.Data.SqlClient.SqlConnection]::new((New-ConnectionString -Database $Database))
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        $command.CommandText = $CommandText
        foreach ($entry in $Parameters.GetEnumerator()) {
            [void]$command.Parameters.AddWithValue($entry.Key, $entry.Value)
        }
        [void]$command.ExecuteNonQuery()
    }
    finally {
        $connection.Dispose()
    }
}

function Save-ImageVariant {
    param(
        [Parameter(Mandatory)][byte[]]$Content,
        [Parameter(Mandatory)][int]$MaximumEdge,
        [Parameter(Mandatory)][string]$Destination
    )

    $sourceStream = [System.IO.MemoryStream]::new($Content, $false)
    try {
        $source = [System.Drawing.Image]::FromStream($sourceStream, $true, $true)
        try {
            $scale = [Math]::Min(1.0, $MaximumEdge / [double][Math]::Max($source.Width, $source.Height))
            $width = [Math]::Max(1, [int][Math]::Round($source.Width * $scale))
            $height = [Math]::Max(1, [int][Math]::Round($source.Height * $scale))
            $bitmap = [System.Drawing.Bitmap]::new($width, $height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
            try {
                $bitmap.SetResolution(96, 96)
                $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
                try {
                    $graphics.Clear([System.Drawing.Color]::White)
                    $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
                    $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                    $graphics.DrawImage($source, 0, 0, $width, $height)
                }
                finally {
                    $graphics.Dispose()
                }

                $jpegCodec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() |
                    Where-Object MimeType -eq 'image/jpeg' |
                    Select-Object -First 1
                $encoderParameters = [System.Drawing.Imaging.EncoderParameters]::new(1)
                try {
                    $encoderParameters.Param[0] = [System.Drawing.Imaging.EncoderParameter]::new(
                        [System.Drawing.Imaging.Encoder]::Quality, [long]85)
                    $bitmap.Save($Destination, $jpegCodec, $encoderParameters)
                }
                finally {
                    $encoderParameters.Dispose()
                }
                return @($width, $height)
            }
            finally {
                $bitmap.Dispose()
            }
        }
        finally {
            $source.Dispose()
        }
    }
    finally {
        $sourceStream.Dispose()
    }
}

if ($PlatformDatabaseName -notmatch '^[A-Za-z][A-Za-z0-9_]{2,62}$') {
    throw 'PlatformDatabaseName contains unsupported characters.'
}

$shopDatabaseName = '{0}_{1:D10}' -f $DatabasePrefix, $GlobalShopId
$sqlcmd = (Get-Command sqlcmd -ErrorAction Stop).Source
$prepareScript = Join-Path $PSScriptRoot 'Prepare-Wjzc-ShopProvisioning.sql'
$newDatabaseScript = Join-Path $PSScriptRoot 'New-ShopDatabase.ps1'
$seedScript = Join-Path $PSScriptRoot 'Seed-ShopDatabase.sql'

if (-not $PSCmdlet.ShouldProcess("$Server/$shopDatabaseName", "Provision isolated database and migrate shop $GlobalShopId")) {
    return
}

$lockConnection = [System.Data.SqlClient.SqlConnection]::new((New-ConnectionString -Database $PlatformDatabaseName))
try {
    $lockConnection.Open()
    $lockCommand = $lockConnection.CreateCommand()
    try {
        $lockCommand.CommandText = @'
DECLARE @result int;
EXEC @result = sys.sp_getapplock
    @Resource = @resource,
    @LockMode = N'Exclusive',
    @LockOwner = N'Session',
    @LockTimeout = 0;
SELECT @result;
'@
        [void]$lockCommand.Parameters.AddWithValue('@resource', "PlatformAdmin.Shop.Provision.$GlobalShopId")
        if ([int]$lockCommand.ExecuteScalar() -lt 0) {
            Write-Host "Shop $GlobalShopId is already being provisioned by another process."
            return
        }
    }
    finally {
        $lockCommand.Dispose()
    }

& $sqlcmd -S $Server -d $PlatformDatabaseName -E -b -f 65001 -i $prepareScript
if ($LASTEXITCODE -ne 0) { throw 'Platform provisioning schema preparation failed.' }

$shopJson = Invoke-ScalarQuery -Database $PlatformDatabaseName -CommandText @'
SELECT (
    SELECT s.Id, s.Name, s.ShopInstanceKey, s.DatabaseName, s.DatabaseProvisioningStatus,
           s.OwnerId, p.PersonGuid AS OwnerGlobalPersonId, p.Username AS OwnerUsername,
           COALESCE(NULLIF(s.SecureUrl, N''), NULLIF(s.Url, N'')) AS ShopUrl,
           (SELECT TOP (1) st.Id FROM dbo.Store st ORDER BY st.Id) AS PlatformStoreId,
           CONVERT(bit, CASE WHEN EXISTS (
               SELECT 1
               FROM dbo.PersonRoles pr
               JOIN dbo.CustomerRole role ON role.Id = pr.CustomerRole_Id
               WHERE pr.Person_Id = s.OwnerId
                 AND role.Active = 1
                 AND role.SystemName = N'ShopAdministrators') THEN 1 ELSE 0 END) AS OwnerHasShopAdministratorRole
    FROM dbo.Shop s
    JOIN dbo.Person p ON p.Id = s.OwnerId
    WHERE s.Id = @shopId
    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER
)
'@ -Parameters @{ '@shopId' = $GlobalShopId }

if ([string]::IsNullOrWhiteSpace([string]$shopJson)) {
    throw "Shop $GlobalShopId does not exist in $PlatformDatabaseName."
}
$shop = $shopJson | ConvertFrom-Json
if (-not $shop.OwnerHasShopAdministratorRole) {
    throw "Person $($shop.OwnerId), owner of shop $GlobalShopId, does not have the active ShopAdministrators role."
}
if (-not $shop.PlatformStoreId) {
    throw 'The platform Store row was not found.'
}
if ($shop.DatabaseName -and $shop.DatabaseName -ne $shopDatabaseName) {
    throw "Shop $GlobalShopId is already assigned to database '$($shop.DatabaseName)'."
}

$resolvedPlatformBaseUrl = if ($PlatformBaseUrl) { $PlatformBaseUrl } else { [string]$shop.ShopUrl }
if ([string]::IsNullOrWhiteSpace($resolvedPlatformBaseUrl)) {
    throw 'No platform base URL was supplied and the Shop row has no URL.'
}

$databaseExists = [int](Invoke-ScalarQuery -Database 'master' -CommandText 'SELECT CASE WHEN DB_ID(@name) IS NULL THEN 0 ELSE 1 END' -Parameters @{ '@name' = $shopDatabaseName }) -eq 1
if ($databaseExists -and -not $Resume) {
    throw "Database '$shopDatabaseName' already exists. Use -Resume only after inspecting that it belongs to this shop."
}

Invoke-NonQuery -Database $PlatformDatabaseName -CommandText @'
UPDATE dbo.Shop
SET DatabaseName = @databaseName,
    DatabaseServer = @databaseServer,
    DatabaseProvisioningStatus = 1
WHERE Id = @shopId;
'@ -Parameters @{
    '@databaseName' = $shopDatabaseName
    '@databaseServer' = $Server
    '@shopId' = $GlobalShopId
}

try {
    if (-not $databaseExists) {
        & $newDatabaseScript -Server $Server -GlobalShopId $GlobalShopId `
            -PlatformStoreId ([int]$shop.PlatformStoreId) `
            -ShopInstanceKey ([Guid]$shop.ShopInstanceKey) `
            -OwnerGlobalPersonId ([Guid]$shop.OwnerGlobalPersonId) `
            -OwnerUsername ([string]$shop.OwnerUsername) `
            -ShopName ([string]$shop.Name) `
            -PlatformBaseUrl $resolvedPlatformBaseUrl `
            -DatabasePrefix $DatabasePrefix -Confirm:$false
    }
    else {
        Invoke-NonQuery -Database $shopDatabaseName -CommandText @'
IF COL_LENGTH(N'dbo.ShopInstance', N'OwnerUsername') IS NULL
BEGIN
    ALTER TABLE dbo.ShopInstance ADD OwnerUsername nvarchar(1000) NULL;
    EXEC sys.sp_executesql N'UPDATE dbo.ShopInstance SET OwnerUsername=@username WHERE Id=1;',
        N'@username nvarchar(1000)', @username=@ownerUsername;
    ALTER TABLE dbo.ShopInstance ALTER COLUMN OwnerUsername nvarchar(1000) NOT NULL;
END;
'@ -Parameters @{ '@ownerUsername' = [string]$shop.OwnerUsername }

        $matchingInstance = Invoke-ScalarQuery -Database $shopDatabaseName -CommandText @'
SELECT COUNT(*) FROM dbo.ShopInstance
WHERE Id = 1 AND GlobalShopId = @shopId AND ShopInstanceKey = @instanceKey
  AND OwnerGlobalPersonId = @ownerPersonId AND OwnerUsername = @ownerUsername
'@ -Parameters @{
            '@shopId' = $GlobalShopId
            '@instanceKey' = [Guid]$shop.ShopInstanceKey
            '@ownerPersonId' = [Guid]$shop.OwnerGlobalPersonId
            '@ownerUsername' = [string]$shop.OwnerUsername
        }
        if ([int]$matchingInstance -ne 1) {
            throw "Existing database '$shopDatabaseName' does not belong to shop $GlobalShopId."
        }
    }

    & $sqlcmd -S $Server -d $shopDatabaseName -E -b -f 65001 -i $seedScript -v `
        "ShopDatabaseName=$shopDatabaseName" "PlatformDatabaseName=$PlatformDatabaseName" "GlobalShopId=$GlobalShopId"
    if ($LASTEXITCODE -ne 0) { throw 'Shop data seeding failed.' }

    $bucketName = 'shop-media'
    $bucketRoot = Join-Path $ObjectStorageRoot $bucketName
    $shopObjectPrefix = "shops/$($shop.ShopInstanceKey.ToString().ToLowerInvariant())"
    [System.IO.Directory]::CreateDirectory($bucketRoot) | Out-Null

    $sourceConnection = [System.Data.SqlClient.SqlConnection]::new((New-ConnectionString -Database $PlatformDatabaseName))
    $targetConnection = [System.Data.SqlClient.SqlConnection]::new((New-ConnectionString -Database $shopDatabaseName))
    try {
        $sourceConnection.Open()
        $targetConnection.Open()
        $sourceCommand = $sourceConnection.CreateCommand()
        $sourceCommand.CommandText = @'
SELECT PictureKey, PictureBinary, MimeType, SeoFilename
FROM dbo.Picture
WHERE ShopId = @shopId AND PictureBinary IS NOT NULL
ORDER BY Id
'@
        [void]$sourceCommand.Parameters.AddWithValue('@shopId', $GlobalShopId)
        $reader = $sourceCommand.ExecuteReader()
        try {
            $displayOrder = 0
            while ($reader.Read()) {
                $pictureKey = $reader.GetGuid(0)
                $content = [byte[]]$reader.GetValue(1)
                $pictureDirectory = Join-Path $bucketRoot "$shopObjectPrefix/legacy/$($pictureKey.ToString('N'))"
                [System.IO.Directory]::CreateDirectory($pictureDirectory) | Out-Null

                $variants = @(
                    @{ Name = 'thumbnail'; Edge = 256 },
                    @{ Name = 'catalog'; Edge = 640 },
                    @{ Name = 'detail'; Edge = 1280 }
                )
                foreach ($variant in $variants) {
                    $objectKey = "$shopObjectPrefix/legacy/$($pictureKey.ToString('N'))/$($variant.Name).jpg"
                    $path = Join-Path $bucketRoot ($objectKey.Replace('/', [System.IO.Path]::DirectorySeparatorChar))
                    $dimensions = Save-ImageVariant -Content $content -MaximumEdge $variant.Edge -Destination $path
                    $stored = [System.IO.File]::ReadAllBytes($path)
                    $hash = [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($stored))

                    $insert = $targetConnection.CreateCommand()
                    $insert.CommandText = @'
IF NOT EXISTS (
    SELECT 1 FROM dbo.ImageAsset
    WHERE SourcePictureKey=@sourcePictureKey AND OwnerType=N'Shop' AND OwnerKey=@ownerKey AND Variant=@variant)
INSERT dbo.ImageAsset
    (SourcePictureKey, OwnerType, OwnerKey, StorageProvider, BucketName, ObjectKey,
     MimeType, Width, Height, Length, Variant, DisplayOrder, ContentHash)
VALUES
    (@sourcePictureKey, N'Shop', @ownerKey, N'FileSystem', @bucketName, @objectKey,
     N'image/jpeg', @width, @height, @length, @variant, @displayOrder, @contentHash);
'@
                    [void]$insert.Parameters.AddWithValue('@sourcePictureKey', $pictureKey)
                    [void]$insert.Parameters.AddWithValue('@ownerKey', [Guid]$shop.ShopInstanceKey)
                    [void]$insert.Parameters.AddWithValue('@bucketName', $bucketName)
                    [void]$insert.Parameters.AddWithValue('@objectKey', $objectKey)
                    [void]$insert.Parameters.AddWithValue('@width', [int]$dimensions[0])
                    [void]$insert.Parameters.AddWithValue('@height', [int]$dimensions[1])
                    [void]$insert.Parameters.AddWithValue('@length', [long]$stored.Length)
                    [void]$insert.Parameters.AddWithValue('@variant', [string]$variant.Name)
                    [void]$insert.Parameters.AddWithValue('@displayOrder', $displayOrder)
                    [void]$insert.Parameters.AddWithValue('@contentHash', $hash)
                    [void]$insert.ExecuteNonQuery()
                    $insert.Dispose()
                }
                $displayOrder++
            }
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $sourceConnection.Dispose()
        $targetConnection.Dispose()
    }

    Invoke-NonQuery -Database $PlatformDatabaseName -CommandText @'
UPDATE dbo.Shop
SET DatabaseProvisioningStatus = 2,
    DatabaseProvisionedOnUtc = SYSUTCDATETIME()
WHERE Id = @shopId;
'@ -Parameters @{ '@shopId' = $GlobalShopId }
}
catch {
    Invoke-NonQuery -Database $PlatformDatabaseName -CommandText @'
UPDATE dbo.Shop SET DatabaseProvisioningStatus = 3 WHERE Id = @shopId;
'@ -Parameters @{ '@shopId' = $GlobalShopId }
    throw
}

$summary = Invoke-ScalarQuery -Database $shopDatabaseName -CommandText @'
SELECT (
    SELECT DB_NAME() DatabaseName,
           (SELECT COUNT(*) FROM dbo.Customer) CustomerCount,
           (SELECT COUNT(*) FROM dbo.Product) ProductCount,
           (SELECT COUNT(*) FROM dbo.ImageAsset) ImageAssetCount
    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)
'@
Write-Host "Provisioned shop ${GlobalShopId}: $summary"
Write-Host "Object storage root: $ObjectStorageRoot"
}
finally {
    $lockConnection.Dispose()
}
