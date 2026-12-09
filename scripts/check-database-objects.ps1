$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$manifestPath = Join-Path $root 'docs/development/database-object-inventory.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$errors = New-Object System.Collections.Generic.List[string]

$files = @()
$files += Get-ChildItem -Path (Join-Path $root 'src/Shared/ShopSchema') -Filter '*.sql' -File
$files += Get-ChildItem -Path (Join-Path $root 'src/PlatformAdmin.API') -Filter '*Schema.sql' -File

$funcPattern = 'CREATE\s+(?:OR\s+REPLACE\s+)?FUNCTION\s+([A-Za-z0-9_."]+)\s*\('
$trigPattern = 'CREATE\s+TRIGGER\s+([A-Za-z0-9_."]+)'
$funcDefs = @()
$trigDefs = @()
$hashes = @{}

foreach ($file in $files) {
    $relative = [System.IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
    $text = Get-Content -LiteralPath $file.FullName -Raw
    $sha = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $hashes[$relative] = $sha
    foreach ($match in [regex]::Matches($text, $funcPattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)) {
        $funcDefs += [pscustomobject]@{ Name = $match.Groups[1].Value; File = $relative }
    }
    foreach ($match in [regex]::Matches($text, $trigPattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)) {
        $trigDefs += [pscustomobject]@{ Name = $match.Groups[1].Value; File = $relative }
    }
}

$funcNames = @($funcDefs | ForEach-Object Name | Sort-Object -Unique)
$trigNames = @($trigDefs | ForEach-Object Name | Sort-Object -Unique)
$manifestFuncNames = @($manifest.functions | ForEach-Object name | Sort-Object)
$manifestTrigNames = @($manifest.triggers | ForEach-Object name | Sort-Object)

if ($funcNames.Count -ne $manifestFuncNames.Count) {
    $errors.Add("函数名字数漂移：SQL=$($funcNames.Count)，清单=$($manifestFuncNames.Count)")
}
if ($trigDefs.Count -ne ($manifest.triggers | ForEach-Object { $_.definitions.Count } | Measure-Object -Sum).Sum) {
    $errors.Add("触发器定义数漂移：SQL=$($trigDefs.Count)，清单=$(($manifest.triggers | ForEach-Object { $_.definitions.Count } | Measure-Object -Sum).Sum)")
}
if ($trigNames.Count -ne $manifestTrigNames.Count) {
    $errors.Add("触发器名字数漂移：SQL=$($trigNames.Count)，清单=$($manifestTrigNames.Count)")
}

foreach ($name in $funcNames) {
    if ($name -notin $manifestFuncNames) { $errors.Add("清单缺少函数：$name") }
}
foreach ($name in $manifestFuncNames) {
    if ($name -notin $funcNames) { $errors.Add("SQL 已删除函数：$name") }
}
foreach ($name in $trigNames) {
    if ($name -notin $manifestTrigNames) { $errors.Add("清单缺少触发器：$name") }
}
foreach ($name in $manifestTrigNames) {
    if ($name -notin $trigNames) { $errors.Add("SQL 已删除触发器：$name") }
}

foreach ($property in $manifest.sourceFiles.PSObject.Properties) {
    $relative = $property.Name
    if (-not $hashes.ContainsKey($relative)) {
        $errors.Add("源文件不存在：$relative")
    } elseif ($hashes[$relative] -ne $property.Value) {
        $errors.Add("源文件哈希漂移：$relative")
    }
}

Write-Host "数据库对象校验：函数 $($manifestFuncNames.Count) 个名字 / $(($manifest.functions | ForEach-Object { $_.definitions.Count } | Measure-Object -Sum).Sum) 个定义；触发器 $($manifestTrigNames.Count) 个名字 / $($trigDefs.Count) 个定义"
if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Host "FAIL $_" -ForegroundColor Red }
    exit 1
}
Write-Host 'PASS'
exit 0
