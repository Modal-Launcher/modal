<#
.SYNOPSIS
    Builds Modal for Linux as an AppImage (one file: chmod +x and run).

.DESCRIPTION
    1. Publishes the launcher as a self-contained linux-x64 app, precompiled like the Windows build.
    2. Lays out an AppDir: the app in usr/bin, AppRun (the launcher script), modal.desktop (which also tells desktops
       Modal opens modal:// links) and the icon.
    3. Packs it with appimagetool (build\tools\linux, from the AppImage project's GitHub releases), run inside a WSL
       Linux distro in extract-and-run mode: nothing is installed there. The runtime at the front of the AppImage is
       build\tools\linux\runtime-x86_64.

    Without WSL (or the tools) it says so and stops without failing, so the Windows build still completes.

    Output: artifacts\Modal-x86_64.AppImage

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build\build-appimage.ps1
#>
param(
    [string]$Configuration = "Release",
    # The WSL distro to pack in (empty: the first one there is)
    [string]$Distro = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
$tools = Join-Path $PSScriptRoot "tools\linux"
$work = Join-Path $artifacts "linux"
$appDir = Join-Path $work "Modal.AppDir"
$output = Join-Path $artifacts "Modal-x86_64.AppImage"

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }
function Skip($why) { Write-Host "`n==> AppImage skipped: $why" -ForegroundColor Yellow; exit 0 }

# ------------------------------------------------------------ what packing needs
$appimagetool = Join-Path $tools "appimagetool-x86_64.AppImage"
$runtime = Join-Path $tools "runtime-x86_64"
if (-not (Test-Path $appimagetool) -or -not (Test-Path $runtime)) { Skip "build\tools\linux has no appimagetool or runtime." }
if (-not (Get-Command wsl -ErrorAction SilentlyContinue)) { Skip "WSL isn't installed." }
if (-not $Distro) {
    # wsl.exe is there on every Windows, installed or not; without WSL it complains on stderr, which "Stop" would make fatal.
    try {
        $ErrorActionPreference = "Continue"
        $Distro = (wsl -l -q 2>$null | ForEach-Object { ($_ -replace "`0", "").Trim() } | Where-Object { $_ } | Select-Object -First 1)
        if ($LASTEXITCODE -ne 0) { $Distro = $null }
    } catch {
        $Distro = $null
    } finally {
        $ErrorActionPreference = "Stop"
    }
}
if (-not $Distro) { Skip "WSL has no Linux distro." }

# ------------------------------------------------------------ the Linux build
Step "Publishing Modal (linux-x64, $Configuration)"
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
$bin = Join-Path $appDir "usr\bin"
dotnet publish (Join-Path $root "src\Modal\Modal.csproj") `
    -c $Configuration -r linux-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:PublishReadyToRun=true `
    -p:DebugType=none `
    -o $bin
if ($LASTEXITCODE -ne 0) { throw "Publishing Modal for Linux failed" }

# ------------------------------------------------------------ the AppDir
Step "Laying out the AppDir"
function WriteLf($path, $text) {
    # Linux reads these: Unix line endings, no byte order mark
    [System.IO.File]::WriteAllText($path, ($text -replace "`r`n", "`n"), (New-Object System.Text.UTF8Encoding $false))
}

WriteLf (Join-Path $appDir "AppRun") @'
#!/bin/sh
# Modal's AppImage starts here. The app is in usr/bin; it keeps its data where Linux apps do ($XDG_DATA_HOME/Modal).
HERE="$(dirname "$(readlink -f "$0")")"
# .NET formats dates and numbers with ICU, which nearly every desktop has; without it, plain formatting instead of not starting.
if ! (ldconfig -p 2>/dev/null | grep -q libicuuc); then
    export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
fi
exec "$HERE/usr/bin/Modal" "$@"
'@

$desktop = @'
[Desktop Entry]
Type=Application
Name=Modal
GenericName=Minecraft launcher
Comment=Play Minecraft with mods, modpacks and your own skins
Exec=Modal %u
Icon=modal
Terminal=false
Categories=Game;
Keywords=minecraft;launcher;mods;modpacks;
MimeType=x-scheme-handler/modal;application/x-modal-module;
StartupWMClass=Modal
'@
WriteLf (Join-Path $appDir "modal.desktop") $desktop
New-Item -ItemType Directory -Force (Join-Path $appDir "usr\share\applications") | Out-Null
WriteLf (Join-Path $appDir "usr\share\applications\modal.desktop") $desktop

$icon = Join-Path $PSScriptRoot "linux\modal.png"
Copy-Item $icon (Join-Path $appDir "modal.png")
Copy-Item $icon (Join-Path $appDir ".DirIcon")
$iconDir = Join-Path $appDir "usr\share\icons\hicolor\256x256\apps"
New-Item -ItemType Directory -Force $iconDir | Out-Null
Copy-Item $icon (Join-Path $iconDir "modal.png")

# ------------------------------------------------------------ packing, in Linux
Step "Packing the AppImage (appimagetool, in WSL: $Distro)"
function LinuxPath($windowsPath) { (wsl -d $Distro -- wslpath -a ($windowsPath -replace '\\', '/')).Trim() }
$lnTools = LinuxPath $tools
$lnAppDir = LinuxPath $appDir
$lnOut = LinuxPath $output

# Packed from a copy on Linux's own disk, so file permissions (the executables) are Linux's and not the Windows drive's.
# A script file run with --exec: a command line would go through WSL's shell first, which expands its $ variables.
$pack = Join-Path $work "pack.sh"
WriteLf $pack @'
set -e
APPDIR="$1"; TOOLS="$2"; OUT="$3"
W=$(mktemp -d)
trap 'rm -rf "$W"' EXIT
# appimagetool unpacks itself into the temp folder and leaves that copy behind: it goes in W, which is removed.
export TMPDIR="$W"
cp -r "$APPDIR" "$W/Modal.AppDir"
chmod 755 "$W/Modal.AppDir/AppRun" "$W/Modal.AppDir/usr/bin/Modal"
# The tools come along too: appimagetool's options take only plain ASCII paths (the project's path has an "á").
cp "$TOOLS/appimagetool-x86_64.AppImage" "$W/appimagetool"
cp "$TOOLS/runtime-x86_64" "$W/runtime"
chmod 755 "$W/appimagetool"
# appimagetool asks file(1) what each binary is built for. Where it isn't installed, a stand-in for this run only:
# every ELF file here is x86-64 (that's what was published).
if ! command -v file >/dev/null 2>&1; then
    mkdir "$W/bin"
    cat > "$W/bin/file" <<'SHIM'
#!/bin/sh
for f; do :; done
if [ "$(head -c 4 "$f" 2>/dev/null | od -An -c | tr -d ' \n')" = "177ELF" ]; then
    echo "ELF 64-bit LSB executable, x86-64, version 1 (SYSV), dynamically linked"
else
    echo "data"
fi
SHIM
    chmod 755 "$W/bin/file"
    PATH="$W/bin:$PATH"
fi
cd "$W"
ARCH=x86_64 ./appimagetool --appimage-extract-and-run --no-appstream --runtime-file runtime Modal.AppDir Modal-x86_64.AppImage
cp Modal-x86_64.AppImage "$OUT"
'@
wsl -d $Distro --exec sh (LinuxPath $pack) $lnAppDir $lnTools $lnOut
if ($LASTEXITCODE -ne 0) { throw "appimagetool failed" }

Remove-Item $work -Recurse -Force
$image = Get-Item $output
Step ("Done: {0} ({1:N1} MB)" -f $image.FullName, ($image.Length / 1MB))
