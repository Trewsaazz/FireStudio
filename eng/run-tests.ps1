<#
.SYNOPSIS
    Runs every FireStudio test suite against an existing build.

.EXAMPLE
    ./eng/run-tests.ps1 -Configuration Debug

    Build first (msbuild FireStudio.sln -p:Configuration=Debug -p:Platform=x64). Exits non-zero if any
    suite fails. On GitHub Actions, failures are also reported as annotations.
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $IncludeSnapshots
)

$root = Split-Path -Parent $PSScriptRoot
$onCi = $env:GITHUB_ACTIONS -eq 'true'

# The core's integration tests run against the embedded engines exactly as FireStudio ships them (both
# engines and FireStudio's firebird.conf), which the core tests' build copies into firebird/ next to them,
# with the test databases from tests/fixtures in fixtures/.
$runtime = Join-Path $root "x64/$Configuration/firebird"
if (-not (Test-Path (Join-Path $runtime 'fbclient.dll'))) {
    Write-Host "Firebird runtime not found in $runtime. Build the solution first."
    if ($onCi) { Write-Host "::error title=Tests::Firebird runtime not found: x64/$Configuration/firebird" }
    exit 1
}
$env:FIRESTUDIO_FIREBIRD_ROOT = $runtime
$env:FIRESTUDIO_TEST_FIXTURES = Join-Path $root "x64/$Configuration/fixtures"

$suites = @(
    @{ Name = 'Core'; Path = "x64/$Configuration/FireStudio.Core.Tests.exe"; Args = @() }
    @{ Name = 'App';  Path = "tests/FireStudio.App.Tests/bin/x64/$Configuration/net10.0-windows/FireStudio.App.Tests.exe"; Args = if ($IncludeSnapshots) { @() } else { @('--filter-not-trait', 'Category=Snapshots') } }
)

$failed = @()
foreach ($suite in $suites) {
    $exe = Join-Path $root $suite.Path
    if (-not (Test-Path $exe)) {
        Write-Host "$($suite.Name) tests not found at $exe. Build the solution first."
        if ($onCi) { Write-Host "::error title=$($suite.Name) tests::Test executable not found: $($suite.Path)" }
        exit 1
    }

    if ($onCi) { Write-Host "::group::$($suite.Name) tests" } else { Write-Host "== $($suite.Name) tests" }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $suiteArgs = $suite.Args
    $output = & $exe @suiteArgs 2>&1 | ForEach-Object { "$_" }
    $exitCode = $LASTEXITCODE
    $sw.Stop()
    $output | Write-Host
    Write-Host "== $($suite.Name) tests finished in $([math]::Round($sw.Elapsed.TotalSeconds, 1))s (exit $exitCode)"
    if ($onCi) { Write-Host '::endgroup::' }

    if ($exitCode -ne 0) {
        $failed += $suite.Name
        if ($onCi) {
            $output | Where-Object { $_.Trim() } | Select-Object -Last 40 |
                ForEach-Object { Write-Host "::error title=$($suite.Name) tests::$_" }
        }
    }
}

if ($failed) {
    Write-Host "Failed suites: $($failed -join ', ')"
    exit 1
}

Write-Host 'All test suites passed.'
