param(
    [string]$Server = 'localhost',
    [string]$Database = 'wjzc',
    [ValidateSet('Platform','Shop','ShopCategories')][string]$Scope = 'Platform',
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
# One-time, read-only export. Runtime projects never load this SQL Server provider.
$tables = @('Person','CustomerRole','PersonRoles','ShopCategory','ShopStorage','Address','Store','Shop','Product',
    'ShopApplication','ShopAgreementDocument','ShopApplicationImage','ShopApplicationAgreementSigning',
    'ShopApplicationDraft','ShopApplicationLocationChange','ShopSelfHosting','PlatformPrivateMessage',
    'PlatformMessageSettings','PlatformMessageSendBatch','PlatformMessageAttachment','ShopApplicationReviewNotice')
$connection = [System.Data.SqlClient.SqlConnection]::new("Server=$Server;Database=$Database;Integrated Security=true;Encrypt=false;TrustServerCertificate=true")
$connection.Open()
if($Scope -eq 'ShopCategories') { $tables = @('ShopCategory') }
if($Scope -eq 'Shop') {
    $command=$connection.CreateCommand();$command.CommandText="SELECT name FROM sys.tables ORDER BY object_id";$reader=$command.ExecuteReader();$tables=@()
    while($reader.Read()){$tables+=$reader.GetString(0)};$reader.Dispose()
}
$transaction = $connection.BeginTransaction([System.Data.IsolationLevel]::Serializable)
try {
    $result = @()
    foreach ($table in $tables) {
        $command = $connection.CreateCommand(); $command.Transaction = $transaction
        $command.CommandText = @'
SELECT c.name AS Name,t.name AS Type,c.max_length AS MaxLength,c.precision AS Precision,c.scale AS Scale,
       c.is_nullable AS Nullable,c.is_identity AS IdentityColumn,dc.definition AS DefaultValue,
       CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id=ic.object_id AND i.index_id=ic.index_id
           WHERE ic.object_id=c.object_id AND ic.column_id=c.column_id AND i.is_primary_key=1) THEN 1 ELSE 0 END) AS PrimaryKey
FROM sys.columns c JOIN sys.types t ON c.user_type_id=t.user_type_id
LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id
WHERE c.object_id=OBJECT_ID(@table) ORDER BY c.column_id;
'@
        $null = $command.Parameters.AddWithValue('@table', "dbo.$table")
        $adapter = [System.Data.SqlClient.SqlDataAdapter]::new($command); $metadata = [System.Data.DataTable]::new(); $null=$adapter.Fill($metadata)
        if (!$metadata.Rows.Count) { throw "Missing source table $table" }
        $columns = @($metadata.Rows | ForEach-Object {
            @{Name=$_.Name;Type=$_.Type;MaxLength=$_.MaxLength;Precision=$_.Precision;Scale=$_.Scale;Nullable=$_.Nullable;
              IdentityColumn=$_.IdentityColumn;DefaultValue=$(if($_.DefaultValue -is [DBNull]){$null}else{$_.DefaultValue});PrimaryKey=$_.PrimaryKey}
        })
        if ($table -eq 'Person') {
            $allowed=@('Id','PersonGuid','Username','Email','Active','Deleted','IsSystemAccount','PasswordFormatId','IsTaxExempt','Star','CreatedOnUtc','LastActivityDateUtc')
            $columns=@($columns | Where-Object {$_.Name -in $allowed})
        }
        $columnSql=($columns | ForEach-Object {'['+$_.Name+']'}) -join ','
        $command.Parameters.Clear(); $command.CommandText="SELECT $columnSql FROM dbo.[$table]"
        $reader=$command.ExecuteReader(); $rows=[System.Collections.Generic.List[object]]::new()
        try {
            while ($reader.Read()) {
                $values=[object[]]::new($reader.FieldCount)
                for($i=0;$i -lt $values.Length;$i++) {
                    $value=$reader.GetValue($i)
                    $values[$i]=if($value -is [DBNull]){$null}elseif($value -is [byte[]]){[Convert]::ToBase64String($value)}elseif($value -is [DateTime]){$value.ToString('o')}else{$value}
                }
                $rows.Add($values)
            }
        } finally {$reader.Dispose()}
        $result+=@{Name=$table;Columns=$columns;Rows=$rows.ToArray()}
        Write-Output "$table : $($rows.Count) rows exported"
    }
    $transaction.Commit()
    @{SourceDatabase=$Database;ExportedAt=[DateTime]::UtcNow.ToString('o');Tables=$result} | ConvertTo-Json -Depth 12 -Compress | Set-Content -LiteralPath $OutputPath -Encoding utf8
} finally { $transaction.Dispose(); $connection.Dispose() }
