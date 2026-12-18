<#
.SYNOPSIS
    Builds the Microsoft Store package (artifacts\msix\FireStudio_<version>_x64.msix).

.DESCRIPTION
    1. Builds the Release configuration (unless -SkipBuild).
    2. Stages the app: the build output without debug files, the Visual C++ runtime the native bridge
       needs, and the .NET Desktop Runtime itself. A package cannot install prerequisites, and the C++/CLI
       bridge cannot be published self-contained (NETSDK1121), so the installed runtime's host and shared
       frameworks are copied next to FireStudio.exe (the app then runs without any .NET on the PC).
    3. Copies the manifest-ready logos from logos\MicrosoftStore\Package.
    4. Writes AppxManifest.xml, builds the package resource index for visual assets with makepri,
       and packs it with makeappx.

    The package is NOT signed: the Store signs what it publishes. To install it on a PC to try it, sign it
    with -TestSign (a self-signed certificate whose subject is the Partner Center publisher) and trust the
    .cer it writes (docs\architecture.md, Packaging).

    The identity values must match Partner Center > Product management > Product identity exactly.

.EXAMPLE
    eng\package-msix.ps1 -SkipBuild
    eng\package-msix.ps1 -SkipBuild -TestSign
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$TestSign,
    [string]$IdentityName = 'AlbertoPalazon.FireStudio',
    [string]$Publisher = 'CN=6C8867F4-2B6D-468F-9B6A-6915E94AE2E4',
    [string]$PublisherDisplayName = 'AlbertoPalazon'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $repo 'src\FireStudio.App\FireStudio.App.csproj'
$buildOutput = Join-Path $repo 'src\FireStudio.App\bin\x64\Release\net10.0-windows'
$logoDirectory = Join-Path $repo 'logos\MicrosoftStore\Package'
$work = Join-Path $repo 'artifacts\msix'
$stage = Join-Path $work 'stage'

# The product version is the one in the project file. The Store wants four numbers, the last one 0.
$project = [xml](Get-Content -LiteralPath $projectFile)
$version = ($project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw "No <Version> in $projectFile" }
$parsed = [version]($version -replace '-.*$', '')
$packageVersion = '{0}.{1}.{2}.0' -f $parsed.Major, $parsed.Minor, [math]::Max($parsed.Build, 0)
Write-Host "FireStudio $version -> package version $packageVersion"

$sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory |
    Where-Object { $_.Name -match '^10\.' -and (Test-Path (Join-Path $_.FullName 'x64\makeappx.exe')) -and (Test-Path (Join-Path $_.FullName 'x64\makepri.exe')) } |
    Sort-Object Name -Descending | Select-Object -First 1
if (-not $sdk) { throw 'makeappx.exe and makepri.exe were not found: install the Windows 10/11 SDK.' }
$makeappx = Join-Path $sdk.FullName 'x64\makeappx.exe'
$makepri = Join-Path $sdk.FullName 'x64\makepri.exe'
$signtool = Join-Path $sdk.FullName 'x64\signtool.exe'

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.cmd') Release x64
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
}
if (-not (Test-Path (Join-Path $buildOutput 'FireStudio.exe'))) { throw "No Release build in $buildOutput" }

# 1. The app files.
if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
& robocopy $buildOutput $stage /E /XF *.pdb *.xml /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }

# 2. The Visual C++ runtime, app-local (as the installer does).
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$crt = Get-ChildItem (Join-Path $vsPath 'VC\Redist\MSVC') -Recurse -Directory -Filter 'Microsoft.VC*.CRT' |
    Where-Object { $_.FullName -match '\\x64\\' -and $_.FullName -notmatch 'onecore|debug' } |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $crt) { throw 'The Visual C++ runtime (Microsoft.VC*.CRT, x64) was not found in the Visual Studio install.' }
Copy-Item (Join-Path $crt.FullName '*.dll') $stage -Force

# 3. The .NET runtime next to the exe: hostfxr.dll beside FireStudio.exe makes the app host look for the
#    frameworks under .\shared (checked by running it with no .NET installed, see the plan).
$dotnet = Join-Path $env:ProgramFiles 'dotnet'
$config = Get-Content (Join-Path $buildOutput 'FireStudio.runtimeconfig.json') -Raw | ConvertFrom-Json
foreach ($framework in $config.runtimeOptions.frameworks) {
    $major = ($framework.version -split '\.')[0]
    $installed = Get-ChildItem (Join-Path $dotnet "shared\$($framework.name)") -Directory |
        Where-Object { $_.Name -like "$major.*" -and $_.Name -notmatch '-' } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $installed) { throw "$($framework.name) $major.x is not installed in $dotnet\shared." }
    Write-Host "$($framework.name) $($installed.Name)"
    $target = Join-Path $stage "shared\$($framework.name)\$($installed.Name)"
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item $installed.FullName $target -Recurse
}
$fxr = Get-ChildItem (Join-Path $dotnet 'host\fxr') -Directory |
    Where-Object { $_.Name -like "$major.*" -and $_.Name -notmatch '-' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
Copy-Item (Join-Path $fxr.FullName 'hostfxr.dll') $stage

# 4. Copy the same logo variants delivered for the Store, including unplated taskbar icons.
$assets = Join-Path $stage 'Assets'
New-Item -ItemType Directory -Force $assets | Out-Null
$logos = Get-ChildItem -LiteralPath $logoDirectory -Filter '*.png' -File -ErrorAction SilentlyContinue
foreach ($required in 'Square44x44Logo.png', 'Square150x150Logo.png', 'StoreLogo.png') {
    if ($required -notin $logos.Name) { throw 'Run eng\generate-app-icon.ps1 to prepare the Store logos.' }
}
Copy-Item -LiteralPath $logos.FullName -Destination $assets

# 5. The manifest.
function Escape([string]$text) { [Security.SecurityElement]::Escape($text) }
$manifest = (Get-Content (Join-Path $PSScriptRoot 'msix\AppxManifest.template.xml') -Raw -Encoding UTF8)
$manifest = $manifest.Replace('{{IdentityName}}', (Escape $IdentityName)).Replace('{{Publisher}}', (Escape $Publisher)).
    Replace('{{PublisherDisplayName}}', (Escape $PublisherDisplayName)).Replace('{{Version}}', $packageVersion)
[IO.File]::WriteAllText((Join-Path $stage 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding($false)))

# 6. Index the qualified images so Windows can select the unplated taskbar icon.
$pri = Join-Path $stage 'resources.pri'
$resourceList = Join-Path $stage 'visual-assets.resfiles'
try {
    $logos | ForEach-Object { 'Assets\' + $_.Name } | Set-Content -LiteralPath $resourceList -Encoding UTF8
    & $makepri new /pr $stage /cf (Join-Path $PSScriptRoot 'msix\priconfig.xml') /mn (Join-Path $stage 'AppxManifest.xml') /of $pri /o
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $pri)) { throw "makepri failed ($LASTEXITCODE)" }
}
finally {
    if (Test-Path -LiteralPath $resourceList) { Remove-Item -LiteralPath $resourceList }
}

# Verify the manifest resource key and its actual target-size/alternate-form candidates.
$priDump = Join-Path $work 'resources.xml'
& $makepri dump /if $pri /of $priDump /dt detailed /o
if ($LASTEXITCODE -ne 0) { throw "makepri dump failed ($LASTEXITCODE)" }
[xml]$resourceIndex = Get-Content -LiteralPath $priDump -Raw
$logoResource = $resourceIndex.SelectSingleNode("//NamedResource[@uri='ms-resource://$IdentityName/Files/Assets/Square44x44Logo.png']")
if (-not $logoResource) { throw 'The resource index does not contain the manifest taskbar logo.' }
foreach ($size in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
    foreach ($form in 'unplated', 'lightunplated') {
        $path = "Assets\Square44x44Logo.targetsize-${size}_altform-$form.png"
        $candidate = $logoResource.SelectSingleNode("Candidate[Value='$path' and QualifierSet/Qualifier[@name='TargetSize' and @value='$size'] and QualifierSet/Qualifier[@name='AlternateForm' and @value='$($form.ToUpperInvariant())']]")
        if (-not $candidate) { throw "The resource index is missing the $size px $form taskbar icon." }
    }
}

# 7. Pack.
$package = Join-Path $work "FireStudio_${packageVersion}_x64.msix"
if (Test-Path $package) { Remove-Item -LiteralPath $package -Force }
& $makeappx pack /d $stage /p $package /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)" }

if ($TestSign) {
    $certificate = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $Publisher -and $_.FriendlyName -eq 'FireStudio MSIX test' } | Select-Object -First 1
    if (-not $certificate) {
        $certificate = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature -FriendlyName 'FireStudio MSIX test' `
            -CertStoreLocation Cert:\CurrentUser\My -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    }
    & $signtool sign /fd SHA256 /sha1 $certificate.Thumbprint $package
    if ($LASTEXITCODE -ne 0) { throw "signtool failed ($LASTEXITCODE)" }
    Export-Certificate -Cert $certificate -FilePath (Join-Path $work 'FireStudio-test.cer') | Out-Null
    Write-Host 'Signed with a self-signed test certificate (do not upload this one: the Store wants the unsigned package).'
}

Write-Host ''
Write-Host "Built $package ($([math]::Round((Get-Item $package).Length / 1MB, 1)) MB)"
