<#
.SYNOPSIS
Runs the EfTurso.FunctionalTests suite (or a filtered subset of it) against Turso Cloud, using
the credentials in test/protocol/.env. This is the release gate: run it before publishing an
alpha, beta or release build. For day-to-day work use test/run-local-tests.ps1 (local sqld).

TURSO_TEST_TARGET is set to "cloud" for the run. The TURSO_URL/TURSO_TOKEN/TURSO_TEST_TARGET
environment variables are removed again when the script exits (even on failure), so they never
leak into the calling PowerShell session.

.PARAMETER Filter
Optional `dotnet test --filter` expression, passed through unchanged
(e.g. "FullyQualifiedName~TursoNorthwindWhereQueryTest").

.EXAMPLE
.\test\protocol\run-cloud-tests.ps1
Runs the full functional suite (~20-25 minutes against Turso Cloud).

.EXAMPLE
.\test\protocol\run-cloud-tests.ps1 -Filter "FullyQualifiedName~TursoNorthwindSelectQueryTest"
Runs just the Select leg.
#>
param(
    [string]$Filter
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$envFile = Join-Path $PSScriptRoot ".env"
$project = Join-Path $repoRoot "test\EfTurso.FunctionalTests\EfTurso.FunctionalTests.csproj"

if (-not (Test-Path $envFile)) {
    throw "Credentials file not found: $envFile (copy it from .env.example and fill in TURSO_URL/TURSO_TOKEN)"
}

if (-not (Test-Path $project)) {
    throw "Test project not found: $project"
}

$vars = @{}
foreach ($line in Get-Content $envFile) {
    $trimmed = $line.Trim()
    if ($trimmed -eq "" -or $trimmed.StartsWith("#")) {
        continue
    }
    $parts = $trimmed.Split("=", 2)
    if ($parts.Count -ne 2) {
        continue
    }
    $vars[$parts[0].Trim()] = $parts[1].Trim()
}

if (-not $vars.ContainsKey("TURSO_URL") -or -not $vars.ContainsKey("TURSO_TOKEN")) {
    throw "TURSO_URL and/or TURSO_TOKEN not found in $envFile"
}

$env:TURSO_URL = $vars["TURSO_URL"]
$env:TURSO_TOKEN = $vars["TURSO_TOKEN"]
$env:TURSO_TEST_TARGET = "cloud"

try {
    if ($Filter) {
        dotnet test $project --filter $Filter
    }
    else {
        dotnet test $project
    }
}
finally {
    # Always clear the credentials from this session, whether the tests passed, failed, or the
    # script was interrupted.
    Remove-Item Env:\TURSO_URL -ErrorAction SilentlyContinue
    Remove-Item Env:\TURSO_TOKEN -ErrorAction SilentlyContinue
    Remove-Item Env:\TURSO_TEST_TARGET -ErrorAction SilentlyContinue
}
