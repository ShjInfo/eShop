# 以 git archive 从指定提交导出发布副本，保证与仓库逐字节一致（WK-20261208-03）。
# 迁移器按 SQL 原始字节 SHA256 校验，禁止用文件复制/同步工具替代本脚本导出。
# 用法：.\deploy\export-release.ps1 -Tag prod-2026.12.08 -Destination D:\eShop-Releases\prod-2026.12.08
# 验证记录：脚本逻辑已用等价原生命令（git archive + tar + git hash-object 逐文件比对）
# 在 tmp\export-drill-wk03 演练：97 个迁移脚本 0 漂移（WK-20261208-03）。
# 同机拆卷（WK-20261208-08）：仓库编排密钥编号已换为开发专用；发布副本必须恢复
# 生产密钥编号，才能继续读到生产卷/固定端口配置。本脚本在导出后自动完成该替换，
# 并校验副本内不再残留开发编号。生产启动脚本另以环境变量显式钉住生产卷双保险。
param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [Parameter(Mandatory = $true)][string]$Destination,
    [string]$Ref = 'HEAD'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

if (Test-Path -LiteralPath $Destination) {
    throw "目标已存在：$Destination。本脚本不覆盖既有副本；请换新目录，旧副本留作 N-1 回退。"
}
$resolvedRef = (git -C $repoRoot rev-parse --verify "$Ref^{commit}").Trim()
if ($LASTEXITCODE -ne 0) { throw "无法解析提交：$Ref" }

New-Item -ItemType Directory -Path $Destination -Force | Out-Null
$tarPath = Join-Path $Destination '.git-archive.tar'
& git -C $repoRoot archive --format=tar -o $tarPath $resolvedRef
if ($LASTEXITCODE -ne 0) { throw "git archive 失败：$resolvedRef" }
& tar -xf $tarPath -C $Destination
if ($LASTEXITCODE -ne 0) { throw "解包失败：$tarPath" }
Remove-Item -LiteralPath $tarPath

# 逐字节校验迁移脚本：归档内容必须与仓库提交完全一致
$drift = 0
$files = git -C $repoRoot ls-tree -r --name-only $resolvedRef -- src/Shared/ShopSchema
foreach ($file in $files) {
    if ($file -notlike '*.sql') { continue }
    $expected = Join-Path $Destination ($file -replace '/', '\')
    if (-not (Test-Path -LiteralPath $expected)) { Write-Warning "缺少脚本：$file"; $drift++; continue }
    $repoHash = (git -C $repoRoot rev-parse "${resolvedRef}:$file").Trim()
    $diskHash = (git -C $repoRoot hash-object -- $expected).Trim()
    if ($repoHash -ne $diskHash) { Write-Warning "字节漂移：$file"; $drift++ }
}
if ($drift -gt 0) { throw "发布副本与仓库不一致（$drift 处），不得用于生产。" }

# 同机拆卷（WK-20261208-08）：把副本 AppHost 的密钥编号恢复为生产存储。
# 仓库当前编号是开发专用（读开发卷）；生产存储钉住 eshop-postgres-data 与固定端口。
$prodSecretsId = 'b99dbce4-17d4-41d2-858a-2b0529d60bb8'
$devSecretsId = '9ac895bc-31eb-485a-b04b-f5e4b6f96ca3'
$csprojPath = Join-Path $Destination 'src\eShop.AppHost\eShop.AppHost.csproj'
if (-not (Test-Path -LiteralPath $csprojPath)) { throw "副本缺少 AppHost 项目文件：$csprojPath" }
$csprojRaw = Get-Content -LiteralPath $csprojPath -Raw -Encoding UTF8
$secretsIdRestored = $false
if ($csprojRaw -match [regex]::Escape($devSecretsId)) {
    $csprojRaw = $csprojRaw.Replace($devSecretsId, $prodSecretsId)
    # 保持 UTF-8 无 BOM，与 git archive 导出一致
    [IO.File]::WriteAllText($csprojPath, $csprojRaw, (New-Object Text.UTF8Encoding $false))
    $secretsIdRestored = $true
    Write-Host '已把副本 AppHost 密钥编号恢复为生产存储（同机拆卷 WK-20261208-08）。'
} elseif ($csprojRaw -notmatch [regex]::Escape($prodSecretsId)) {
    throw "副本 AppHost 密钥编号既非开发也非生产存储，请人工核对：$csprojPath"
}
$verifyRaw = Get-Content -LiteralPath $csprojPath -Raw -Encoding UTF8
if ($verifyRaw -match [regex]::Escape($devSecretsId) -or $verifyRaw -notmatch [regex]::Escape($prodSecretsId)) {
    throw '副本密钥编号校验失败：仍含开发编号或缺生产编号，不得用于生产。'
}

$manifest = [ordered]@{
    tag = $Tag
    commit = $resolvedRef
    exportedAt = (Get-Date).ToString('o')
    method = 'git archive'
    schemaFilesVerified = @($files | Where-Object { $_ -like '*.sql' }).Count
    prodSecretsIdRestored = $secretsIdRestored
}
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Destination 'export-manifest.json') -Encoding utf8
Write-Host "导出完成：$Destination"
Write-Host "提交：$resolvedRef · 迁移脚本逐字节校验 $($manifest.schemaFilesVerified) 个通过"