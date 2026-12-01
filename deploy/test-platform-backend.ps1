# Runs the platform backend suite against an ephemeral, loopback-only PostgreSQL instance.
[CmdletBinding()]
param(
    [string]$Filter,
    [ValidateRange(200, 500)][int]$MaxConnections = 200,
    [string]$PostgresImage = 'docker.io/ankane/pgvector:latest',
    [ValidatePattern('^[a-zA-Z0-9_-]+$')]
    [string]$RunName = ('run-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repoRoot = Split-Path $PSScriptRoot -Parent
$outputDirectory = Join-Path $repoRoot "artifacts/platform-backend-tests/$RunName"
$containerName = 'eshop-platform-tests-' + [guid]::NewGuid().ToString('N')
$containerId = $null
$originalConnection = $env:ESHOP_TEST_PLATFORM_CONNECTION
$originalPassword = $env:POSTGRES_PASSWORD
$originalDirectory = Get-Location
$exitCode = 1
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$events = Join-Path $outputDirectory 'database-lifecycle.txt'
function Record([string]$Message) {
    ((Get-Date -Format 'yyyy-MM-ddTHH:mm:sszzz') + ' ' + $Message) | Tee-Object -FilePath $events -Append
}

try {
    Set-Location $repoRoot
    # Use an already available image. Never pull an unreviewed image as part of running tests.
    & docker image inspect $PostgresImage --format '{{.Id}}' > (Join-Path $outputDirectory 'postgres-image.txt')
    if ($LASTEXITCODE -ne 0) { throw "PostgreSQL image is not available locally: $PostgresImage" }
    $env:POSTGRES_PASSWORD = [guid]::NewGuid().ToString('N')
    # Password is inherited, not placed in command arguments, logs, or repository files.
    $created = & docker run --detach --name $containerName --label 'cn.jieshanghui.purpose=platform-backend-tests' `
        --env POSTGRES_PASSWORD --publish '127.0.0.1::5432' $PostgresImage postgres -c "max_connections=$MaxConnections"
    if ($LASTEXITCODE -ne 0) { throw 'Could not start isolated PostgreSQL.' }
    $containerId = ($created | Select-Object -Last 1).Trim()
    if ($containerId -notmatch '^[a-f0-9]{64}$') { throw 'Unexpected Docker container identifier.' }
    Record "Created isolated container $containerName ($containerId); requested max_connections=$MaxConnections."

    $ready = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        & docker exec $containerId pg_isready -U postgres *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw 'Isolated PostgreSQL did not become ready.' }
    $portMapping = & docker port $containerId 5432
    if ($LASTEXITCODE -ne 0 -or $portMapping -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Unexpected PostgreSQL port mapping.' }
    $testPort = $Matches[1]
    $capacity = & docker exec $containerId psql -U postgres -d postgres -At -c 'SHOW max_connections;'
    if ($LASTEXITCODE -ne 0 -or [int]$capacity -ne $MaxConnections) { throw 'PostgreSQL connection capacity verification failed.' }
    Record "Verified PostgreSQL loopback port=$testPort, max_connections=$capacity; no business database used."
    $env:ESHOP_TEST_PLATFORM_CONNECTION = "Host=127.0.0.1;Port=$testPort;Username=postgres;Password=$($env:POSTGRES_PASSWORD);Database=postgres"
    $env:POSTGRES_PASSWORD = $originalPassword
    & dotnet build 'tests/PlatformAdmin.UnitTests/PlatformAdmin.UnitTests.csproj' --configuration Debug `
        --artifacts-path (Join-Path $outputDirectory 'build') -p:TreatWarningsAsErrors=false 2>&1 |
        Tee-Object -FilePath (Join-Path $outputDirectory 'build.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Backend test build failed; see build.txt.' }
    $testAssembly = Join-Path $outputDirectory 'build/bin/PlatformAdmin.UnitTests/debug/PlatformAdmin.UnitTests.dll'
    if (-not (Test-Path -LiteralPath $testAssembly)) { throw 'Built test assembly was not found.' }
    $arguments = @($testAssembly, '--timeout', '45m', '--output', 'Detailed', '--report-trx',
        '--results-directory', (Join-Path $outputDirectory 'TestResults'))
    if ($Filter) { $arguments += @('--filter', $Filter) }
    Record "Starting PlatformAdmin.UnitTests; filtered=$([bool]$Filter)."
    & dotnet @arguments 2>&1 | Tee-Object -FilePath (Join-Path $outputDirectory 'tests.txt')
    $exitCode = $LASTEXITCODE
    Record "Test process exit code=$exitCode."
}
catch {
    Record ('Runner error: ' + $_.Exception.Message)
    $exitCode = 1
}
finally {
    $env:ESHOP_TEST_PLATFORM_CONNECTION = $originalConnection
    $env:POSTGRES_PASSWORD = $originalPassword
    if ($containerId -match '^[a-f0-9]{64}$') {
        $actualId = & docker inspect $containerName --format '{{.Id}}' 2>$null
        if ($LASTEXITCODE -eq 0 -and $actualId -eq $containerId) {
            $remaining = & docker exec $containerId psql -U postgres -d postgres -At -c "SELECT datname FROM pg_database WHERE datname NOT IN ('postgres','template0','template1') ORDER BY datname;"
            if ($LASTEXITCODE -eq 0) { Record "Remaining test databases: $(@($remaining).Count)." }
            & docker rm --force --volumes $containerId | Out-Null
            if ($LASTEXITCODE -eq 0) { Record 'Removed isolated container and its temporary volumes.' }
            else { Record 'ERROR: isolated container cleanup failed.'; $exitCode = 1 }
        }
        else { Record 'ERROR: cleanup identity verification failed; no container was removed.'; $exitCode = 1 }
    }
    Set-Location $originalDirectory
}
Write-Output "Test artifacts: $outputDirectory"
exit $exitCode
