<#
.SYNOPSIS
    Builds the FireStudio setup program (artifacts\installer\FireStudio-Setup-<version>.exe).

.DESCRIPTION
    1. Builds the Release configuration (unless -SkipBuild).
    2. Stages the app: the build output without debug files, plus the Visual C++ runtime the native
       bridge needs (the C++/CLI bridge cannot be published self-contained, so FireStudio runs on the
       installed .NET Desktop Runtime; the installer fetches that from the cache below when missing).
    3. Downloads the .NET Desktop Runtime installer once into artifacts\installer\prereq.
    4. Compiles eng\installer\FireStudio.iss with Inno Setup 6.
    5. With -SigningKeyPath, installs the public update key and signs latest.json with the private key.
       Keep the same Ed25519 seed file outside the repository and build output across releases.

    The installer is not code-signed: Windows SmartScreen shows "Unknown publisher" until it is.
    Needs Inno Setup 6:  winget install JRSoftware.InnoSetup

.EXAMPLE
    eng\package-installer.ps1
    eng\package-installer.ps1 -SkipBuild
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [string]$Notes,
    [string]$SigningKeyPath = $env:FIRESTUDIO_UPDATE_PRIVATE_KEY
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $repo 'src\FireStudio.App\FireStudio.App.csproj'
$buildOutput = Join-Path $repo 'src\FireStudio.App\bin\x64\Release\net10.0-windows'
$work = Join-Path $repo 'artifacts\installer'
$stage = Join-Path $work 'stage'
$prereq = Join-Path $work 'prereq'
$runtimeUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe'
$runtimeFile = 'windowsdesktop-runtime-win-x64.exe'

# The product version is the one in the project file, so the exe, the installer and the roadmap agree.
$project = [xml](Get-Content -LiteralPath $projectFile)
$version = ($project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw "No <Version> in $projectFile" }
$parsed = [version]($version -replace '-.*$', '')
$numericVersion = '{0}.{1}.{2}.0' -f $parsed.Major, $parsed.Minor, [math]::Max($parsed.Build, 0)
Write-Host "FireStudio $version ($numericVersion)"

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup' }

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.cmd') Release x64
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
}
if (-not (Test-Path (Join-Path $buildOutput 'FireStudio.exe'))) { throw "No Release build in $buildOutput" }

# Reject a key that could be copied into the installer or removed by staging.
if ($SigningKeyPath) {
    $keyFile = Get-Item -LiteralPath $SigningKeyPath
    foreach ($folder in @($buildOutput, $stage)) {
        if ($keyFile.FullName.StartsWith($folder + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Keep the private update key outside the build and staging directories.'
        }
    }
}

# Stage the app files.
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $stage, $prereq | Out-Null
& robocopy $buildOutput $stage /E /XF *.pdb *.xml /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }

# The native bridge needs a newer Visual C++ runtime than most PCs have; ship it next to the exe (app-local).
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$crt = Get-ChildItem (Join-Path $vsPath 'VC\Redist\MSVC') -Recurse -Directory -Filter 'Microsoft.VC*.CRT' |
    Where-Object { $_.FullName -match '\\x64\\' -and $_.FullName -notmatch 'onecore|debug' } |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $crt) { throw 'The Visual C++ runtime (Microsoft.VC*.CRT, x64) was not found in the Visual Studio install.' }
Write-Host "Visual C++ runtime: $($crt.FullName)"
Copy-Item (Join-Path $crt.FullName '*.dll') $stage -Force

# Ship only the verification key alongside FireStudio.exe, including for -SkipBuild.
$updateKey = $null
if ($SigningKeyPath) {
    Add-Type -Path (Join-Path $stage 'BouncyCastle.Cryptography.dll')
    $keyBytes = [IO.File]::ReadAllBytes($keyFile.FullName)
    if ($keyBytes.Length -ne 32) {
        $keyBytes = [Convert]::FromBase64String([IO.File]::ReadAllText($keyFile.FullName))
    }
    if ($keyBytes.Length -ne 32) { throw 'Expected a raw or base64-encoded 32-byte Ed25519 seed.' }
    $updateKey = [Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters]::new($keyBytes, 0)
    [IO.File]::WriteAllBytes((Join-Path $stage 'FireStudio.update.pub'), $updateKey.GeneratePublicKey().GetEncoded())
}

# The .NET Desktop Runtime installer, downloaded once and cached.
$runtimePath = Join-Path $prereq $runtimeFile
if (-not (Test-Path $runtimePath)) {
    Write-Host "Downloading the .NET Desktop Runtime from $runtimeUrl"
    Invoke-WebRequest -Uri $runtimeUrl -OutFile "$runtimePath.part"
    Move-Item "$runtimePath.part" $runtimePath
}
$signature = Get-AuthenticodeSignature $runtimePath
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Microsoft') {
    Remove-Item $runtimePath -Force
    throw "The downloaded runtime installer is not signed by Microsoft ($($signature.Status)); deleted it."
}

& $iscc "/DAppVersion=$version" "/DNumericVersion=$numericVersion" "/DStageDir=$stage" "/DPrereqDir=$prereq" "/DOutputDir=$work" "/DRepoDir=$repo" '/DDotNetMajor=10' (Join-Path $PSScriptRoot 'installer\FireStudio.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }

$setup = Join-Path $work "FireStudio-Setup-$version.exe"

# latest.json is what the app's update check reads: upload it next to the setup .exe on the update site.
# Pass -Notes to say what changed; pass -SigningKeyPath (or set FIRESTUDIO_UPDATE_PRIVATE_KEY) to sign
# the manifest payload with the release Ed25519 private key (32-byte base64 or raw file).
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$payload = [ordered]@{ version = $version; url = "FireStudio-Setup-$version.exe"; sha256 = $hash }
$manifest = [ordered]@{ version = $version; url = "FireStudio-Setup-$version.exe"; sha256 = $hash }
if ($updateKey) {
    if ($Notes) { $payload.notes = $Notes }
    $payloadJson = ($payload | ConvertTo-Json -Compress)
    $payloadBytes = [Text.Encoding]::UTF8.GetBytes($payloadJson)
    $payloadPart = [Convert]::ToBase64String($payloadBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    $signer = [Org.BouncyCastle.Crypto.Signers.Ed25519Signer]::new()
    $signer.Init($true, $updateKey)
    $signedBytes = [Text.Encoding]::ASCII.GetBytes($payloadPart)
    $signer.BlockUpdate($signedBytes, 0, $signedBytes.Length)
    $sigBytes = $signer.GenerateSignature()
    $sigPart = [Convert]::ToBase64String($sigBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    $manifest.signed = "$payloadPart.$sigPart"
} else {
    Write-Warning 'No -SigningKeyPath / FIRESTUDIO_UPDATE_PRIVATE_KEY provided; latest.json will be unsigned and rejected by FireStudio.'
}
if ($Notes) { $manifest.notes = $Notes }
[IO.File]::WriteAllText((Join-Path $work 'latest.json'), ($manifest | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))

Write-Host ''
Write-Host "Built $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB)"
