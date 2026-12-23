#!/usr/bin/env bash
# Makes Modal.app and Modal-macos-<arm64|x64>.dmg, with the packages Modal updates itself from.
#
#   packaging/macos/build.sh <arm64|x64> <version> [out folder]
#
# Needs the .NET SDK; on a Mac also vpk (Velopack's tool, the version of the package in src/Modal/Modal.csproj).
# Anywhere else it stops after an unsigned Modal.app and Modal-macos-<arch>.tar.gz, which is enough to look the bundle over.
#
# Signing: Apple silicon only runs signed code, so without anything set it's signed ad hoc ("-"). With a Developer ID:
#   MACOS_SIGN_IDENTITY   "Developer ID Application: Name (TEAM)", in a keychain that's unlocked
#   MACOS_NOTARY_PROFILE  the profile `xcrun notarytool store-credentials` made: notarized and stapled too
set -euo pipefail

ARCH="${1:?arm64 or x64}"
VERSION="${2:?version}"
OUT="${3:-artifacts/macos-$ARCH}"
case "$ARCH" in
  arm64) MACHO=arm64 ;;
  x64) MACHO=x86_64 ;;
  *) echo "arm64 or x64, not '$ARCH'"; exit 1 ;;
esac
MINIMUM=12.0 # what .NET 8 supports
IDENTITY="${MACOS_SIGN_IDENTITY:--}"
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
APP="$OUT/Modal.app"

# Only what this script makes is cleared
mkdir -p "$OUT"
rm -rf "$APP" "$OUT/releases" "$OUT/dmg"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

if [ -n "${MODAL_PUBLISHED:-}" ]; then
  cp -R "$MODAL_PUBLISHED/." "$APP/Contents/MacOS/"
else
  # Not one file: macOS checks each library's own signature, and unpacking them at every start would be slower.
  # No game sandbox: its helper has never been tried on a Mac, and Modal hides the setting when it isn't there.
  dotnet publish "$ROOT/src/Modal/Modal.csproj" -c Release -r "osx-$ARCH" --self-contained true \
    -p:PublishSingleFile=false -p:PublishReadyToRun=true -p:DebugType=none -p:ModalSandbox=false \
    -p:Version="$VERSION" -o "$APP/Contents/MacOS"
fi
test -f "$APP/Contents/MacOS/Modal" || { echo "The published Modal is missing"; exit 1; }

# Only code goes in MacOS: codesign takes anything else there for unsigned code
for text in THIRD-PARTY-NOTICES.txt; do
  if [ -f "$APP/Contents/MacOS/$text" ]; then mv "$APP/Contents/MacOS/$text" "$APP/Contents/Resources/"; fi
done
cp "$ROOT/LICENSE" "$APP/Contents/Resources/LICENSE"
cp "$HERE/Modal.icns" "$APP/Contents/Resources/Modal.icns"
# "2.0.0-dev.3" isn't a version to macOS, which wants numbers only
sed -e "s/@SHORT_VERSION@/${VERSION%%[-+]*}/g" -e "s/@MINIMUM@/$MINIMUM/g" -e "s/@ARCH@/$MACHO/g" "$HERE/Info.plist" > "$APP/Contents/Info.plist"
printf 'APPL????' > "$APP/Contents/PkgInfo"
find "$APP/Contents" -type f -exec chmod 644 {} +
chmod 755 "$APP/Contents/MacOS/Modal"
if [ -f "$APP/Contents/MacOS/createdump" ]; then chmod 755 "$APP/Contents/MacOS/createdump"; fi

if [ "$(uname)" != Darwin ]; then
  # (Windows has no executable bit to keep, so the archive says it itself)
  cd "$OUT"
  tar --owner=0 --group=0 --mode='u=rwX,go=rX' --exclude='Modal.app/Contents/MacOS/Modal' -cf "Modal-macos-$ARCH.tar" Modal.app
  tar --owner=0 --group=0 --mode=755 -rf "Modal-macos-$ARCH.tar" Modal.app/Contents/MacOS/Modal
  gzip -f "Modal-macos-$ARCH.tar"
  echo "Not on a Mac: made $APP (unsigned) and Modal-macos-$ARCH.tar.gz. A Mac makes the .dmg."
  exit 0
fi

plutil -lint "$APP/Contents/Info.plist" "$HERE/entitlements.plist"

# Velopack adds its updater, signs everything (from the inside out) and makes the update packages. Each processor has its
# own channel, so a Mac is only ever offered its own build.
SIGN=(--signAppIdentity "$IDENTITY" --signEntitlements "$HERE/entitlements.plist")
if [ "$IDENTITY" != - ] && [ -n "${MACOS_NOTARY_PROFILE:-}" ]; then SIGN+=(--notaryProfile "$MACOS_NOTARY_PROFILE"); fi
mkdir -p "$OUT/releases"
if [ -n "${MODAL_LAST_RELEASE:-}" ]; then
  # The last release's package, if it has one, is what a smaller update is worked out from
  vpk download github --repoUrl "$MODAL_LAST_RELEASE" --channel "osx-$ARCH" ${GH_TOKEN:+--token "$GH_TOKEN"} -o "$OUT/releases" || true
  rm -f "$OUT/releases/Modal-$VERSION-osx-$ARCH-full.nupkg" "$OUT/releases/Modal-$VERSION-osx-$ARCH-delta.nupkg"
fi
pack() {
  vpk pack --packId Modal --packVersion "$VERSION" --packDir "$APP" --mainExe Modal --packTitle Modal --packAuthors Modal \
    --runtime "osx-$ARCH" --channel "osx-$ARCH" --noInst "$@" --outputDir "$OUT/releases"
}
adhoc() { codesign --force --deep --options runtime --entitlements "$HERE/entitlements.plist" --sign - "$1"; }
RESIGN=no
if ! pack "${SIGN[@]}"; then
  # vpk is made for a Developer ID: should it not take an ad-hoc signature, it's signed here instead
  [ "$IDENTITY" = - ] || exit 1
  rm -f "$OUT/releases"/*"$VERSION-osx-$ARCH"* "$OUT/releases"/*Portable.zip
  adhoc "$APP"
  pack
  RESIGN=yes
fi

# The disk image holds the very app the packages do
rm -rf "$APP"
mkdir -p "$OUT/dmg"
ditto -x -k "$(ls "$OUT"/releases/*Portable.zip)" "$OUT/dmg"
if [ "$RESIGN" = yes ]; then adhoc "$OUT/dmg/Modal.app"; fi
codesign --verify --deep --strict --verbose=2 "$OUT/dmg/Modal.app"
ditto "$OUT/dmg/Modal.app" "$APP"
ln -s /Applications "$OUT/dmg/Applications"
DMG="$OUT/Modal-macos-$ARCH.dmg"
rm -f "$DMG"
hdiutil create -volname Modal -srcfolder "$OUT/dmg" -fs HFS+ -format UDZO -ov "$DMG"
rm -rf "$OUT/dmg"
if [ "$IDENTITY" != - ]; then
  codesign --force --timestamp --sign "$IDENTITY" "$DMG"
  if [ -n "${MACOS_NOTARY_PROFILE:-}" ]; then
    xcrun notarytool submit "$DMG" --keychain-profile "$MACOS_NOTARY_PROFILE" --wait
    xcrun stapler staple "$DMG"
  fi
fi
echo "Made $DMG"
