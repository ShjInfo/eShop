# 独立启动 Identity.API 的开发入口（不经编排）。
# 配置分层与明文凭据移除（WK-20261208-11）：数据库口令不再写在本文件。
# 连接串来源优先级：
#   1. 环境变量 ConnectionStrings__identitydb（调用方显式注入）
#   2. 开发密钥存储（dotnet user-secrets，AppHost 开发编号）的 Postgres:Password
#      ＋ Resources:postgres:tcp:port（或 Postgres:FixedPort）拼出本机连接串
# 两者都没有时直接报错，不回落任何默认口令。
$ErrorActionPreference = 'Stop'

$conn = $env:ConnectionStrings__identitydb
if ([string]::IsNullOrWhiteSpace($conn)) {
    $secretsPath = Join-Path $env:APPDATA 'Microsoft\UserSecrets\9ac895bc-31eb-485a-b04b-f5e4b6f96ca3\secrets.json'
    if (-not (Test-Path -LiteralPath $secretsPath)) {
        throw "未提供 ConnectionStrings__identitydb，且找不到开发密钥存储：$secretsPath。请先配置开发密钥（见 docs/admin-aspire-deployment.md）。"
    }
    $secrets = Get-Content -LiteralPath $secretsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $password = $secrets.'Postgres:Password'
    $port = $secrets.'Resources:postgres:tcp:port'
    if ([string]::IsNullOrWhiteSpace($port)) { $port = $secrets.'Postgres:FixedPort' }
    if ([string]::IsNullOrWhiteSpace($password) -or [string]::IsNullOrWhiteSpace($port)) {
        throw '开发密钥存储缺少 Postgres:Password 或 postgres 端口，无法构造 identitydb 连接串。'
    }
    $conn = "Host=127.0.0.1;Port=$port;Database=identitydb;Username=postgres;Password=$password"
}
$env:ConnectionStrings__identitydb = $conn

$env:Identity__Url = "https://localhost:5243"
$env:ASPNETCORE_ENVIRONMENT = "Development"
# 开发便利显式开关（WK-20261208-06）：本脚本为开发入口，显式开启。
$env:ESHOP_ENABLE_DEV_ENDPOINTS = "true"
$exe = Join-Path $PSScriptRoot 'artifacts\bin\Identity.API\debug\Identity.API.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "找不到 Identity.API 产物：$exe。请先构建。" }
Start-Process -FilePath $exe -ArgumentList "--urls","https://localhost:5243" -WorkingDirectory (Join-Path $PSScriptRoot 'src\Identity.API')