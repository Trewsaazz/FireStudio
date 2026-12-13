<#
.SYNOPSIS
    Renders FireStudio's screens to PNG for design review (docs/snapshots.md).

.EXAMPLE
    ./eng/snapshots.ps1
    ./eng/snapshots.ps1 -Themes all
    ./eng/snapshots.ps1 -Themes Merlot,Obsidian -Screen TableDataCompare

    Build first (eng\build.cmd). The images go to artifacts/snapshots/<Theme>/<screen>.png.
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    # Theme names, or "all". Default: Merlot and Linen.
    [string[]] $Themes,
    # Part of a test name in tests/FireStudio.App.Tests/Snapshots/ScreenSnapshots.cs, e.g. "WelcomePage".
    [string] $Screen
)

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root "tests/FireStudio.App.Tests/bin/x64/$Configuration/net10.0-windows/FireStudio.App.Tests.exe"
if (-not (Test-Path $exe)) {
    Write-Host "App tests not found at $exe. Build the solution first."
    exit 1
}

$previousThemes = $env:FIRESTUDIO_SNAPSHOT_THEMES
if ($Themes) { $env:FIRESTUDIO_SNAPSHOT_THEMES = $Themes -join ',' }

$arguments = @('--filter-trait', 'Category=Snapshots')
if ($Screen) { $arguments += @('--filter-method', "*$Screen*") }

try {
    & $exe @arguments
    $code = $LASTEXITCODE
}
finally {
    $env:FIRESTUDIO_SNAPSHOT_THEMES = $previousThemes
}

Write-Host "Snapshots: $(Join-Path $root 'artifacts/snapshots')"
exit $code
