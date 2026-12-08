# CI 发布产物校验（WK-20261208-13，评审稿 P0-4/P1-2）：
# 对 release-artifact.yml 产出的 tar.gz 做两级校验——包整体 SHA256 与包内逐文件清单，
# 通过后才允许解包部署；预发布/生产晋级同一产物，禁止部署时重新 build。
# 用法：.\deploy\verify-release-artifact.ps1 -Package .\eshop-server-abc12345.tar.gz -ExpectedSha256 <CI 摘要值> [-ExtractTo D:\eShop-Releases\candidate-abc12345]
# 校验失败即抛错退出，不产出解包目录；-ExtractTo 目标已存在时拒绝覆盖（旧副本留作 N-1 回退）。
param(
    [Parameter(Mandatory = $true)][string]$Package,
    [Parameter(Mandatory = $true)][string]$ExpectedSha256,
    [string]$ExtractTo
)

$ErrorActionPreference = 'Stop'
$packagePath = (Resolve-Path -LiteralPath $Package).Path

# 1) 包整体哈希（与 CI 步骤摘要/`.sha256` 文件比对，忽略大小写）
$actual = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
if ($actual -ne $ExpectedSha256.Trim().ToUpperInvariant()) {
    throw "包哈希不符：期望 $ExpectedSha256，实际 $actual。产物可能被替换或下载不完整，禁止部署。"
}
Write-Host "包哈希一致：$actual"

if ($ExtractTo -and (Test-Path -LiteralPath $ExtractTo)) {
    throw "解包目标已存在：$ExtractTo。本脚本不覆盖既有目录；请换新目录，旧副本留作 N-1 回退。"
}

# 2) 解包到受控临时目录后逐文件核对清单（tar 为 Windows 10+ 自带 bsdtar）
$staging = Join-Path ([IO.Path]::GetTempPath()) ("eshop-artifact-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
try {
    & tar -xzf $packagePath -C $staging
    if ($LASTEXITCODE -ne 0) { throw "解包失败：$packagePath" }

    $sumsPath = Join-Path $staging 'SHA256SUMS.txt'
    $manifestPath = Join-Path $staging 'artifact-manifest.json'
    if (-not (Test-Path -LiteralPath $sumsPath)) { throw '包内缺少 SHA256SUMS.txt，不是 release-artifact.yml 产物。' }
    if (-not (Test-Path -LiteralPath $manifestPath)) { throw '包内缺少 artifact-manifest.json，不是 release-artifact.yml 产物。' }

    $drift = 0; $checked = 0
    foreach ($line in Get-Content -LiteralPath $sumsPath) {
        # sha256sum 文本模式行格式：<64hex>␠␠<相对路径>（路径可含空格）
        if ($line -notmatch '^([0-9a-fA-F]{64})  (.+)$') { Write-Warning "清单行格式异常：$line"; $drift++; continue }
        $expectedHash = $Matches[1].ToUpperInvariant()
        $relative = $Matches[2] -replace '/', '\'
        if ($relative -eq 'SHA256SUMS.txt') { continue }  # 清单不自哈希
        $filePath = Join-Path $staging $relative
        if (-not (Test-Path -LiteralPath $filePath)) { Write-Warning "缺少文件：$relative"; $drift++; continue }
        $fileHash = (Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash
        if ($fileHash -ne $expectedHash) { Write-Warning "字节漂移：$relative"; $drift++ }
        $checked++
    }
    if ($drift -gt 0) { throw "产物与清单不一致（$drift 处），不得用于部署。" }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    Write-Host "逐文件校验通过：$checked 个文件 · commit $($manifest.commit) · 构建于 $($manifest.builtAt)"

    if ($ExtractTo) {
        # 校验通过才落位；同盘移动避免二次复制，跨盘由 Move-Item 自动复制删除
        Move-Item -LiteralPath $staging -Destination $ExtractTo
        Write-Host "已解包到：$ExtractTo"
    }
} finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
}
