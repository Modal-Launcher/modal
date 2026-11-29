<#
.SYNOPSIS
    Builds Modal and its installer.

.DESCRIPTION
    1. Publishes the launcher as a self-contained Windows app (no .NET install needed), precompiled
       (ReadyToRun): measured on 2026-10-22, the first frame comes about 2.3x sooner (3.3 s to 1.4 s) with
       about a quarter less CPU at start-up and the same memory, for ~50 MB more on disk.
    2. Packs it with Velopack (vpk, the updater's packaging tool), which makes the release files installed copies
       update from: Modal-<version>-full.nupkg (and a -delta.nupkg against the last release on GitHub, when there is
       one) and releases.win.json. Velopack's portable zip, which updates itself too, becomes Modal-portable.zip.
    3. Publishes ModalSetup.exe with that full package embedded: setup lays it out the way Velopack expects.
    4. Builds the Linux AppImage (build-appimage.ps1). The AppImage on GitHub is Velopack's, built by the release
       workflow (.github/workflows/release.yml).

    Needs vpk: dotnet tool install -g vpk --version 1.2.161 (the same version as the Velopack package).

    Output: artifacts\ModalSetup.exe, artifacts\Modal-portable.zip, artifacts\velopack\ (the update files to attach
    to the GitHub release) and artifacts\Modal-x86_64.AppImage

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build\build.ps1
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    # Where releases are published: the last one's package is the base for the delta update.
    [string]$Repository = "https://github.com/Modal-Launcher/modal"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
$appOut = Join-Path $artifacts "app"
$setupOut = Join-Path $artifacts "setup"
$velopack = Join-Path $artifacts "velopack"

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in Directory.Build.props" }

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    $toolPath = Join-Path $env:USERPROFILE ".dotnet\tools"
    if (Test-Path (Join-Path $toolPath "vpk.exe")) { $env:PATH += ";$toolPath" }
    else { throw "vpk isn't installed: dotnet tool install -g vpk --version 1.2.161" }
}

# Only what this build makes is replaced: anything else kept in artifacts (the demo video, its thumbnails) stays.
New-Item -ItemType Directory -Force $artifacts | Out-Null
foreach ($made in $appOut, $setupOut, $velopack, (Join-Path $artifacts "ModalSetup.exe"), (Join-Path $artifacts "Modal-portable.zip"), (Join-Path $artifacts "Modal-x86_64.AppImage")) {
    if (Test-Path $made) { Remove-Item $made -Recurse -Force }
}

Step "Publishing Modal $version ($Runtime, $Configuration)"
dotnet publish (Join-Path $root "src\Modal\Modal.csproj") `
    -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:PublishReadyToRun=true `
    -p:DebugType=none `
    -o $appOut
if ($LASTEXITCODE -ne 0) { throw "Publishing Modal failed" }

Step "Fetching the last release's package (the base for a delta update)"
vpk download github --repoUrl $Repository --channel win -o $velopack
if ($LASTEXITCODE -ne 0) { Write-Host "    Couldn't fetch it: this release has only the full package." -ForegroundColor Yellow }
# Rebuilding a version that's already published fetches that same version: vpk won't pack over it. Only older ones stay.
Get-ChildItem $velopack -Filter *.nupkg -ErrorAction SilentlyContinue | Where-Object {
    $_.Name -match '^Modal-(.+?)-(full|delta)\.nupkg$' -and [version]($Matches[1] -replace '-.*$', '') -ge [version]($version -replace '-.*$', '')
} | Remove-Item -Force

Step "Packing Modal with Velopack"
# No shortcuts from Velopack: ModalSetup.exe makes them, and an update leaves them as they are.
vpk pack --packId Modal --packVersion $version --packDir $appOut --mainExe Modal.exe `
    --packTitle Modal --packAuthors Modal --runtime $Runtime `
    --icon (Join-Path $root "src\Modal\Assets\modal.ico") --shortcuts None --noInst `
    --outputDir $velopack
if ($LASTEXITCODE -ne 0) { throw "Packing with Velopack failed" }

$fullPackage = Join-Path $velopack "Modal-$version-full.nupkg"
if (-not (Test-Path $fullPackage)) { throw "Velopack didn't make $fullPackage" }
Move-Item (Join-Path $velopack "Modal-win-Portable.zip") (Join-Path $artifacts "Modal-portable.zip")

Step "Publishing ModalSetup.exe"
dotnet publish (Join-Path $root "src\Modal.Installer\Modal.Installer.csproj") `
    -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    "-p:PayloadPath=$fullPackage" `
    -o $setupOut
if ($LASTEXITCODE -ne 0) { throw "Publishing the installer failed" }

Copy-Item (Join-Path $setupOut "ModalSetup.exe") (Join-Path $artifacts "ModalSetup.exe")
Remove-Item $setupOut -Recurse -Force

$setup = Get-Item (Join-Path $artifacts "ModalSetup.exe")
Step ("Done: {0} ({1:N1} MB)" -f $setup.FullName, ($setup.Length / 1MB))
Write-Host "    Attach to the GitHub release with ModalSetup.exe and Modal-portable.zip: Modal-$version-*.nupkg from $velopack first, then releases.win.json"

# Linux gets the same build, as an AppImage (skipped, with a note, where WSL isn't available)
& (Join-Path $PSScriptRoot "build-appimage.ps1") -Configuration $Configuration
