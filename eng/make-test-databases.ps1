<#
.SYNOPSIS
    Builds the test databases in tests/fixtures with older Firebird versions: fb3-ods12.fdb (Firebird 3.0,
    ODS 12.0) and fb4-ods13.fdb (Firebird 4.0, ODS 13.0).

.DESCRIPTION
    Firebird 5, which FireStudio builds with, cannot create databases in an older on-disk structure, so
    the compatibility tests use these files, checked in. Run this script by hand only to change them (for
    example after editing tests/fixtures/sample.sql); it is not part of the build.

    For each version it downloads the official Windows x64 kit, verifies its SHA-256, and runs that kit's
    own isql on its embedded engine (the kit's firebird.conf is limited to that engine, so a Firebird
    server running on this machine is never used) to create the database and run sample.sql. It then
    checks the ODS of the result before replacing the fixture.

.EXAMPLE
    ./eng/make-test-databases.ps1
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # Windows PowerShell's download progress bar slows downloads a lot

$root = Split-Path -Parent $PSScriptRoot
$fixtures = Join-Path $root 'tests/fixtures'
$sample = Join-Path $fixtures 'sample.sql'

$kits = @(
    @{
        File = 'fb3-ods12.fdb'; Engine = 'Engine12'; Ods = '12.0'
        Url = 'https://github.com/FirebirdSQL/firebird/releases/download/v3.0.14/Firebird-3.0.14.33856-0-x64.zip'
        Sha256 = 'A070BC5633F9FB5AD261D87D19276324679E8EC77AFB03A2BEC056BA7E2D2DAD'
    }
    @{
        File = 'fb4-ods13.fdb'; Engine = 'Engine13'; Ods = '13.0'
        Url = 'https://github.com/FirebirdSQL/firebird/releases/download/v4.0.7/Firebird-4.0.7.3271-0-x64.zip'
        Sha256 = 'D1CCBFF156750EA712635DC49B3A1405FD1C9F23A952B018C885E7BA6AF59D06'
    }
)

$work = Join-Path ([IO.Path]::GetTempPath()) "firestudio-test-databases-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null

try {
    foreach ($kit in $kits) {
        $name = [IO.Path]::GetFileNameWithoutExtension($kit.File)
        $archive = Join-Path $work "$name.zip"
        $kitDir = Join-Path $work $name

        Write-Host "== $($kit.File): downloading $($kit.Url)"
        Invoke-WebRequest -Uri $kit.Url -OutFile $archive -UseBasicParsing
        $hash = (Get-FileHash $archive -Algorithm SHA256).Hash
        if ($hash -ne $kit.Sha256) {
            throw "SHA-256 mismatch for $($kit.Url): expected $($kit.Sha256), got $hash"
        }
        Expand-Archive $archive -DestinationPath $kitDir

        # Only the kit's own embedded engine: never a server, whatever runs on this machine.
        "Providers = $($kit.Engine)" | Add-Content (Join-Path $kitDir 'firebird.conf') -Encoding ascii

        $database = Join-Path $work $kit.File
        $script = Join-Path $work "$name.sql"
        $create = "set sql dialect 3;`ncreate database '$database' user 'SYSDBA' page_size 8192 default character set utf8;`n"
        $check = "`nselect mon`$ods_major || '.' || mon`$ods_minor as ods from mon`$database;`nexit;`n"
        [IO.File]::WriteAllText($script, $create + [IO.File]::ReadAllText($sample) + $check, (New-Object Text.UTF8Encoding $false))

        $output = & (Join-Path $kitDir 'isql.exe') -q -ch UTF8 -bail -i $script 2>&1 | ForEach-Object { "$_" }
        if ($LASTEXITCODE -ne 0) {
            $output | Write-Host
            throw "isql failed for $($kit.File)"
        }
        if (-not ($output -match "^\s*$([regex]::Escape($kit.Ods))\s*$")) {
            $output | Write-Host
            throw "$($kit.File) does not have ODS $($kit.Ods)"
        }

        Copy-Item $database (Join-Path $fixtures $kit.File) -Force
        Write-Host "   wrote tests/fixtures/$($kit.File) (ODS $($kit.Ods))"
    }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
