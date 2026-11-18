param(
    [string]$RepositoryRoot = (Join-Path $PSScriptRoot '../..'),
    [ValidateRange(30, 900)][int]$TimeoutSeconds = 300,
    [switch]$RequireAndroidEndpoints
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
Add-Type -AssemblyName System.Net.Http
$RepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)
$appHost = Join-Path $RepositoryRoot 'src/eShop.AppHost/eShop.AppHost.csproj'
if (!(Test-Path -LiteralPath $appHost)) { throw '找不到本仓库的 eShop.AppHost。' }
$stateRoot = Join-Path $RepositoryRoot '.codex/local-backend'
[IO.Directory]::CreateDirectory($stateRoot) | Out-Null
$logPath = Join-Path $stateRoot 'startup.log'
$deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
$httpHandler = New-Object System.Net.Http.HttpClientHandler
$httpHandler.UseProxy = $false
$http = $null
$startupLock = $null

function Write-Status([string]$Message) {
    Write-Output $Message
    Add-Content -LiteralPath $logPath -Encoding UTF8 -Value ("{0:o} {1}" -f [DateTime]::Now, $Message)
}
function Assert-TimeRemaining {
    if ([DateTime]::UtcNow -ge $deadline) { throw "等待本机后端就绪超时。日志：$logPath" }
}
function Find-Tool([string]$Name, [string]$Fallback) {
    $command = Get-Command $Name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    if (Test-Path -LiteralPath $Fallback) { return $Fallback }
    throw "缺少 $Name，请先安装开发依赖。"
}
function Invoke-Tool([string]$Command, [string[]]$Arguments) {
    Assert-TimeRemaining
    # Native stderr is diagnostic data, not a terminating PowerShell error on Windows PowerShell 5.
    $ErrorActionPreference = 'Continue'
    $output = @(& $Command @Arguments 2>&1)
    $code = $LASTEXITCODE
    # Successful JSON snapshots may contain service credentials; retain only status in the log.
    Add-Content -LiteralPath $logPath -Encoding UTF8 -Value ("{0} {1}: exit {2}" -f [IO.Path]::GetFileName($Command), $Arguments[0], $code)
    if ($code -ne 0) {
        $output | Out-String | Add-Content -LiteralPath $logPath -Encoding UTF8
        throw "命令执行失败（退出码 $code），请查看 $logPath"
    }
    return ($output -join [Environment]::NewLine)
}
function Test-DockerReady {
    $ErrorActionPreference = 'Continue'
    $null = & $docker info --format '{{.ServerVersion}}' 2>$null
    return $LASTEXITCODE -eq 0
}
function Get-OwnedAppHost {
    $json = Invoke-Tool $aspire @('ps', '--format', 'Json', '--non-interactive')
    $hosts = $json | ConvertFrom-Json
    foreach ($candidate in $hosts) {
        if ($candidate -and $candidate.PSObject.Properties['appHostPath'] -and
            [string]::Equals([IO.Path]::GetFullPath($candidate.appHostPath), $appHost, [StringComparison]::OrdinalIgnoreCase)) {
            return $candidate
        }
    }
}
function Test-JsonEndpoint([string]$Url, [string]$ExpectedProperty) {
    try {
        $response = $http.GetAsync($Url).GetAwaiter().GetResult()
        try {
            if (!$response.IsSuccessStatusCode) { return $false }
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            return $null -ne $body.PSObject.Properties[$ExpectedProperty]
        } finally { $response.Dispose() }
    } catch { return $false }
}
function Test-BackendReady {
    try {
        $platformHealth = $http.GetAsync('http://localhost:50858/health').GetAwaiter().GetResult()
        try { if (!$platformHealth.IsSuccessStatusCode) { return $false } } finally { $platformHealth.Dispose() }
    } catch { return $false }
    $identityUrl = if ($RequireAndroidEndpoints) { 'https://localhost:5243' } else { 'http://localhost:5223' }
    return (Test-JsonEndpoint "$identityUrl/.well-known/openid-configuration" 'token_endpoint') -and
        (Test-JsonEndpoint 'http://localhost:11632/api/catalog/items?PageSize=1&PageIndex=0&api-version=2.0' 'data') -and
        (Test-JsonEndpoint 'http://localhost:8080/gateway/health' 'service') -and
        (!$RequireAndroidEndpoints -or (Test-BasketReady))
}
function Get-AppHostSnapshot {
    $json = Invoke-Tool $aspire @('describe', '--apphost', $appHost, '--format', 'Json', '--non-interactive')
    return ($json | ConvertFrom-Json)
}
function Test-BasketReady {
    if (!(Test-BasketListener)) { return $false }
    $snapshot = Get-AppHostSnapshot
    foreach ($name in @('basket-api', 'redis')) {
        $resource = $snapshot.resources | Where-Object displayName -eq $name | Select-Object -First 1
        if (!$resource -or $resource.state -ne 'Running' -or $resource.healthStatus -ne 'Healthy') { return $false }
    }
    return $true
}
function Test-BasketListener {
    try {
        # Windows PowerShell 5 cannot send cleartext HTTP/2. Kestrel's specific
        # protocol rejection confirms that the HTTP/2 backend has accepted the
        # connection, beyond just having the Aspire proxy listen on this port.
        $response = $http.GetAsync('http://localhost:5221/health').GetAwaiter().GetResult()
        try {
            return $response.StatusCode -eq [Net.HttpStatusCode]::BadRequest -and
                $response.Content.ReadAsStringAsync().GetAwaiter().GetResult().Contains('HTTP/2 only endpoint')
        } finally { $response.Dispose() }
    } catch { return $false }
}
function Test-AppHostFailed {
    $snapshot = Get-AppHostSnapshot
    $requiredResources = @('identity-api', 'catalog-api', 'platform-admin-api', 'platform-gateway', 'mobile-bff', 'postgres', 'eventbus')
    if ($RequireAndroidEndpoints) { $requiredResources += @('basket-api', 'redis') }
    return @($snapshot.resources | Where-Object {
        $_.displayName -in $requiredResources -and
        $_.state -in @('FailedToStart', 'Finished', 'Exited', 'RuntimeUnhealthy')
    }).Count -gt 0
}

try {
    $http = New-Object System.Net.Http.HttpClient($httpHandler)
    $http.Timeout = [TimeSpan]::FromSeconds(3)
    # A file lock also coordinates separate VS/client processes. It is released automatically after crashes.
    while ($null -eq $startupLock) {
        Assert-TimeRemaining
        try { $startupLock = [IO.File]::Open((Join-Path $stateRoot 'startup.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
        catch [IO.IOException] { Start-Sleep -Milliseconds 500 }
    }
    Set-Location -LiteralPath $RepositoryRoot
    $docker = Find-Tool 'docker.exe' (Join-Path $env:ProgramFiles 'Docker/Docker/resources/bin/docker.exe')
    $aspire = Find-Tool 'aspire' (Join-Path $env:USERPROFILE '.dotnet/tools/aspire.cmd')
    $env:PATH = (Join-Path $env:ProgramFiles 'dotnet') + ';' + $env:PATH
    Write-Status '正在检查 Docker 引擎…'
    if (!(Test-DockerReady)) {
        $desktop = Join-Path $env:ProgramFiles 'Docker/Docker/Docker Desktop.exe'
        if (!(Test-Path -LiteralPath $desktop)) { throw '未安装 Docker Desktop，请先安装并完成首次设置。' }
        Write-Status '正在启动 Docker Desktop，等待引擎就绪…'
        Start-Process -FilePath $desktop -WindowStyle Hidden | Out-Null
        while (!(Test-DockerReady)) { Assert-TimeRemaining; Start-Sleep -Seconds 2 }
    }
    $ownedHost = Get-OwnedAppHost
    if (!$ownedHost) {
        Write-Status '正在启动本仓库 eShop 后端…'
        $null = Invoke-Tool $aspire @('start', '--apphost', $appHost, '--non-interactive', '--format', 'Json')
    } else {
        Write-Status '已找到本仓库后端，正在检查接口…'
    }
    $restarted = $false
    $nextStateCheck = [DateTime]::UtcNow.AddSeconds(8)
    while (!(Test-BackendReady)) {
        Assert-TimeRemaining
        if ([DateTime]::UtcNow -ge $nextStateCheck) {
            if (Test-AppHostFailed) {
                if ($restarted) { throw "后端启动失败，请查看 Aspire 面板及 $logPath" }
                Write-Status '检测到本仓库后端启动失败，正在重新启动…'
                $null = Invoke-Tool $aspire @('stop', '--apphost', $appHost, '--non-interactive')
                $null = Invoke-Tool $aspire @('start', '--apphost', $appHost, '--non-interactive', '--format', 'Json')
                $restarted = $true
            }
            Write-Status '正在等待本机后端接口就绪…'
            $nextStateCheck = [DateTime]::UtcNow.AddSeconds(10)
        }
        Start-Sleep -Seconds 2
    }
    Write-Status '本机后端已就绪，正在连接客户端…'
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
} finally {
    if ($http) { $http.Dispose() } else { $httpHandler.Dispose() }
    if ($startupLock) { $startupLock.Dispose() }
}
