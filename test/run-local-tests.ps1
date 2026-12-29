<#
.SYNOPSIS
Runs the whole test suite against a local sqld container (Docker), then stops the container.

.DESCRIPTION
Starts the sqld service from docker-compose.yml, waits until it is healthy, runs the unit,
provider and functional (conformance) test projects against http://localhost:8080, and tears the
container down again (wiping its data) even when tests fail.

A green local run is necessary but not sufficient: before publishing an alpha, beta or release
build, also run test/protocol/run-cloud-tests.ps1 against Turso Cloud.

.PARAMETER Engine
sqld (the default) for libSQL, or turso-database for Turso Database behind the test server of
test/turso-database-server, on http://127.0.0.1:8081.

.PARAMETER Filter
Optional `dotnet test --filter` expression, passed through unchanged
(e.g. "FullyQualifiedName~TursoNorthwindWhereQueryTest").

.PARAMETER KeepRunning
Leave the container running afterwards (faster re-runs while iterating).

.EXAMPLE
.\test\run-local-tests.ps1

.EXAMPLE
.\test\run-local-tests.ps1 -Engine turso-database

.EXAMPLE
.\test\run-local-tests.ps1 -Filter "FullyQualifiedName~TursoNorthwindSelectQueryTest" -KeepRunning
#>
param(
    [ValidateSet("sqld", "turso-database")]
    [string]$Engine = "sqld",
    [string]$Filter,
    [switch]$KeepRunning
)

# "Continue", not "Stop": docker/dotnet write progress to stderr, which Windows PowerShell 5.1 would
# turn into terminating errors. Exit codes are checked explicitly instead.
$ErrorActionPreference = "Continue"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projects = @(
    "test\EfTurso.Client.Tests\EfTurso.Client.Tests.csproj",
    "test\EfTurso.Data.Tests\EfTurso.Data.Tests.csproj",
    "test\EfTurso.Tests\EfTurso.Tests.csproj",
    "test\EfTurso.FunctionalTests\EfTurso.FunctionalTests.csproj",
    "test\EfTurso.Database.Tests\EfTurso.Database.Tests.csproj",
    "test\EfTurso.Database.Provider.Tests\EfTurso.Database.Provider.Tests.csproj",
    "test\EfTurso.Database.FunctionalTests\EfTurso.Database.FunctionalTests.csproj"
) | ForEach-Object { Join-Path $repoRoot $_ }

$env:TURSO_TEST_TARGET = if ($Engine -eq "turso-database") { "turso-database" } else { "local" }
$failed = $false

Push-Location $repoRoot
try {
    docker compose --profile turso-database up -d --build --wait $Engine
    if ($LASTEXITCODE -ne 0) {
        Write-Error "$Engine did not become healthy (docker compose up exited with $LASTEXITCODE)."
        exit 1
    }

    foreach ($project in $projects) {
        if ($Filter) {
            dotnet test $project --filter $Filter
        }
        else {
            dotnet test $project
        }
        if ($LASTEXITCODE -ne 0) {
            $failed = $true
        }
    }
}
finally {
    Remove-Item Env:\TURSO_TEST_TARGET -ErrorAction SilentlyContinue
    if (-not $KeepRunning) {
        docker compose --profile turso-database rm -s -f -v $Engine
    }
    Pop-Location
}

if ($failed) {
    exit 1
}
