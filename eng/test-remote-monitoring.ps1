<#
.SYNOPSIS
    Runs the remote monitoring tests against disposable Firebird 3 and 5 servers.
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [ValidateSet(3, 5)]
    [int[]] $Engine = @(3, 5)
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$testExe = Join-Path $repoRoot "tests/FireStudio.App.Tests/bin/x64/$Configuration/net10.0-windows/FireStudio.App.Tests.exe"
if (-not (Test-Path -LiteralPath $testExe -PathType Leaf)) {
    throw "Run eng/build.cmd $Configuration x64 before running the remote monitoring tests."
}

$originalFirebirdRoot = $env:FIREBIRD
$originalFirebirdLock = $env:FIREBIRD_LOCK
$originalTestDirectory = $env:FIRESTUDIO_MONITOR_TEST_DIRECTORY
$originalTestPassword = $env:FIRESTUDIO_MONITOR_TEST_PASSWORD
$originalTestPort = $env:FIRESTUDIO_MONITOR_TEST_PORT

foreach ($majorVersion in $Engine) {
    $kitDirectory = if ($majorVersion -eq 3) { 'third_party/firebird-engine12' } else { 'third_party/firebird' }
    $kit = Get-ChildItem -LiteralPath (Join-Path $repoRoot $kitDirectory) -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'firebird.exe') -PathType Leaf } |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $kit) { throw "Missing Firebird kit in $kitDirectory." }

    $temporaryRoot = [IO.Directory]::CreateTempSubdirectory('firestudio-monitoring-')
    $copy = Join-Path $temporaryRoot.FullName 'server'
    $server = $null
    try {
        Copy-Item -LiteralPath $kit.FullName -Destination $copy -Recurse
        $serverLog = Join-Path $copy 'firebird.log'
        if (Test-Path -LiteralPath $serverLog) { Remove-Item -LiteralPath $serverLog }
        $lockPath = Join-Path $temporaryRoot.FullName 'lock'
        New-Item -ItemType Directory -Path $lockPath | Out-Null
        $env:FIREBIRD_LOCK = $lockPath
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        $listener.Start()
        try { $port = $listener.LocalEndpoint.Port }
        finally { $listener.Stop() }

        Add-Content -LiteralPath (Join-Path $copy 'firebird.conf') -Encoding ascii -Value @(
            '', 'RemoteBindAddress = 127.0.0.1', "RemoteServicePort = $port"
        )
        $password = [Guid]::NewGuid().ToString('N').Substring(0, 16)
        $sql = Join-Path $temporaryRoot.FullName 'init.sql'
        "create or alter user SYSDBA password '$password' using plugin Srp;`ncommit;`nexit;" |
            Set-Content -LiteralPath $sql -Encoding ascii
        $env:FIREBIRD = $copy
        & (Join-Path $copy 'isql.exe') -user SYSDBA -q -i $sql security.db
        if ($LASTEXITCODE -ne 0) { throw 'Could not initialize the disposable security database.' }
        Remove-Item -LiteralPath $sql

        $server = Start-Process -FilePath (Join-Path $copy 'firebird.exe') -ArgumentList '-a' -WorkingDirectory $copy -WindowStyle Hidden -PassThru
        $env:FIREBIRD = $originalFirebirdRoot
        $deadline = (Get-Date).AddSeconds(30)
        $ready = $false
        do {
            if ($server.HasExited) { throw "Disposable Firebird $($kit.Name) exited before listening." }
            try {
                $client = [Net.Sockets.TcpClient]::new('127.0.0.1', $port)
                $client.Dispose()
                $ready = $true
            }
            catch [Net.Sockets.SocketException] { Start-Sleep -Milliseconds 250 }
        } until ($ready -or (Get-Date) -ge $deadline)
        if (-not $ready) { throw "Disposable Firebird $($kit.Name) did not start listening." }

        Write-Host "Testing Firebird $($kit.Name) on loopback."
        $env:FIRESTUDIO_MONITOR_TEST_DIRECTORY = $copy
        $env:FIRESTUDIO_MONITOR_TEST_PASSWORD = $password
        $env:FIRESTUDIO_MONITOR_TEST_PORT = "$port"
        & $testExe --filter-class '*RemoteMonitoringDatabaseTests' --progress off --timeout 2m
        if ($LASTEXITCODE -ne 0) {
            if (Test-Path -LiteralPath $serverLog) {
                Select-String -LiteralPath $serverLog -Pattern 'trace|plugin' | ForEach-Object { Write-Host $_.Line }
            }
            throw "Remote monitoring tests failed on Firebird $($kit.Name)."
        }
    }
    finally {
        $env:FIREBIRD = $originalFirebirdRoot
        $env:FIREBIRD_LOCK = $originalFirebirdLock
        $env:FIRESTUDIO_MONITOR_TEST_DIRECTORY = $originalTestDirectory
        $env:FIRESTUDIO_MONITOR_TEST_PASSWORD = $originalTestPassword
        $env:FIRESTUDIO_MONITOR_TEST_PORT = $originalTestPort
        if ($null -ne $server) {
            if (-not $server.HasExited) { $server.Kill($true) }
            $server.WaitForExit()
            $server.Dispose()
        }
        $resolved = (Resolve-Path -LiteralPath $temporaryRoot.FullName).ProviderPath
        $tempPath = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        if (-not $resolved.StartsWith($tempPath, [StringComparison]::OrdinalIgnoreCase) -or
            -not [IO.Path]::GetFileName($resolved).StartsWith('firestudio-monitoring-', [StringComparison]::Ordinal)) {
            throw "Unexpected temporary server path: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
