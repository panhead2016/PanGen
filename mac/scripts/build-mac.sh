#!/usr/bin/env bash
# PanGen for Mac — build PanGen.app and a ZIP.
#
# What this script actually does, and where:
#   * Any OS with the .NET 8 SDK: osx-arm64 self-contained publish,
#     hand-assembled .app bundle, ZIP.
#   * On Linux: ad-hoc signing with rcodesign if RCODESIGN points at it.
#     rcodesign signs the Mach-O binaries but does not seal the managed
#     .dll/.json files into CodeResources the way Apple's codesign does;
#     whether macOS accepts the bundle is unverified from Linux.
#   * On macOS (future, NOT done for 1.0-beta.1): Apple's own codesign
#     would be `codesign --force --deep --sign - PanGen.app` followed by
#     `codesign --verify --deep --verbose=2 PanGen.app`, and a DMG would be
#     `hdiutil create -volname PanGen -srcfolder PanGen.app -ov -format UDZO PanGen.dmg`.
#     1.0-beta.1 shipped ZIP only, with no Apple codesign verify and no DMG:
#     it was cross-built on Linux and is UNTESTED ON REAL MAC HARDWARE.
set -euo pipefail

VERSION="1.0-beta.1"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
OUT="${OUT:-$ROOT/dist}"
PUBLISH="$OUT/publish-osx-arm64"
APP="$OUT/PanGen.app"

rm -rf "$PUBLISH" "$APP"
mkdir -p "$OUT"

"$DOTNET" publish "$ROOT/PanGenMac/PanGenMac.csproj" -c Release -r osx-arm64 \
  --self-contained true -o "$PUBLISH"

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUBLISH"/. "$APP/Contents/MacOS/"
rm -f "$APP/Contents/MacOS"/*.pdb
chmod +x "$APP/Contents/MacOS/PanGen"
[ -f "$ROOT/assets/PanGen.icns" ] && cp "$ROOT/assets/PanGen.icns" "$APP/Contents/Resources/PanGen.icns"
printf 'APPL????' > "$APP/Contents/PkgInfo"

# LSMinimumSystemVersion is the app's own floor (11.0, the .NET apphost's),
# deliberately below the engine's macOS 26.2 requirement: on an older Mac
# the app must still launch far enough to say plainly why generation is
# blocked, instead of macOS refusing it with a generic dialog. Setup
# enforces 26.2+ before any download. CFBundleShortVersionString stays
# numeric (1.0); CFBundleVersion distinguishes the beta; the UI and release
# name say 1.0-beta.1.
cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleName</key>
	<string>PanGen</string>
	<key>CFBundleDisplayName</key>
	<string>PanGen for Mac</string>
	<key>CFBundleIdentifier</key>
	<string>com.panhead2016.pangen.mac</string>
	<key>CFBundleExecutable</key>
	<string>PanGen</string>
	<key>CFBundleIconFile</key>
	<string>PanGen</string>
	<key>CFBundlePackageType</key>
	<string>APPL</string>
	<key>CFBundleShortVersionString</key>
	<string>1.0</string>
	<key>CFBundleVersion</key>
	<string>1.0.0-beta.1</string>
	<key>CFBundleInfoDictionaryVersion</key>
	<string>6.0</string>
	<key>LSMinimumSystemVersion</key>
	<string>11.0</string>
	<key>NSHighResolutionCapable</key>
	<true/>
	<key>NSPrincipalClass</key>
	<string>NSApplication</string>
	<key>NSHumanReadableCopyright</key>
	<string>Panhead Industries. PanGen for Mac 1.0-beta.1 - UNTESTED ON REAL MAC HARDWARE.</string>
</dict>
</plist>
PLIST

chmod -R u+rwX,go+rX "$APP"
chmod +x "$APP/Contents/MacOS/PanGen"

if [ "$(uname)" = "Darwin" ]; then
  echo "macOS host: signing with Apple's codesign (ad-hoc) and verifying."
  codesign --force --deep --sign - "$APP"
  codesign --verify --deep --verbose=2 "$APP"
elif [ -n "${RCODESIGN:-}" ]; then
  echo "Linux host: ad-hoc signing with rcodesign. Bundle sealing and real-Mac acceptance are UNVERIFIED."
  "$RCODESIGN" sign "$APP"
else
  echo "WARNING: no signer available. Unsigned arm64 code will not run on Apple Silicon." >&2
fi

cd "$OUT"
rm -f "PanGen-Mac-$VERSION.zip"
zip -qr "PanGen-Mac-$VERSION.zip" PanGen.app
echo "Built $OUT/PanGen-Mac-$VERSION.zip"
shasum -a 256 "PanGen-Mac-$VERSION.zip" 2>/dev/null || sha256sum "PanGen-Mac-$VERSION.zip"
