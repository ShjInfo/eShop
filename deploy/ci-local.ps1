param(
    [switch]$SkipTests,
    [switch]$Full
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet build eShop.Web.slnf -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "server build failed: $LASTEXITCODE" }

    if (-not $SkipTests) {
        $projects = @(
            'tests/PlatformAdmin.UnitTests/PlatformAdmin.UnitTests.csproj',
            'tests/WebApp.UnitTests/WebApp.UnitTests.csproj'
        )
        foreach ($project in $projects) {
            if (-not (Test-Path -LiteralPath $project)) { throw "missing test project: $project" }
            dotnet test $project -c Release --no-build --nologo --no-restore
            if ($LASTEXITCODE -ne 0) { throw "tests failed: $project" }
        }
    }

    if ($Full) {
        dotnet test eShop.Web.slnf -c Release --no-build --nologo --no-restore
        if ($LASTEXITCODE -ne 0) { throw "full test run failed" }
    }
    Write-Host 'CI_LOCAL_OK'
}
finally {
    Pop-Location
}
