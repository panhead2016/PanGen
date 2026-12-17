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

VERSION="${VERSION:-2.0-beta.1}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
OUT="${OUT:-$ROOT/dist}"
PUBLISH="$OUT/publish-osx-arm64"
APP="$OUT/PanGen.app"

rm -rf "$PUBLISH" "$APP"
mkdir -p "$OUT"

# Single-file publish is a signing fix, learned the hard way: 1.0-beta.1
# shipped ~190 managed .dll/.json files loose in Contents/MacOS, rcodesign
# could not seal non-Mach-O files there, and macOS called the quarantined
# app "damaged". Single-file embeds the managed assemblies in the apphost,
# so Contents/MacOS holds only Mach-O (apphost + native dylibs), all of
# which rcodesign signs and seals. Native libs stay external (no self-
# extract) so they are signed in place too.
"$DOTNET" publish "$ROOT/PanGenMac/PanGenMac.csproj" -c Release -r osx-arm64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=false -o "$PUBLISH"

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
# numeric (2.0); CFBundleVersion distinguishes the beta; the UI and release
# name say 2.0-beta.1.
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
	<string>2.0</string>
	<key>CFBundleVersion</key>
	<string>2.0.0-beta.1</string>
	<key>CFBundleInfoDictionaryVersion</key>
	<string>6.0</string>
	<key>LSMinimumSystemVersion</key>
	<string>11.0</string>
	<key>NSHighResolutionCapable</key>
	<true/>
	<key>NSPrincipalClass</key>
	<string>NSApplication</string>
	<key>NSHumanReadableCopyright</key>
	<string>Panhead Industries. PanGen for Mac 2.0-beta.1 - beta, ad-hoc signed, not notarized.</string>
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

# Seal check: every file in the bundle except the main executable,
# Info.plist and PkgInfo must appear in CodeResources. 1.0-beta.1 failed
# this (managed dlls unsealed) and macOS said "damaged" — never again.
python3 - "$APP" <<'PYEOF'
import os, plistlib, sys
app = sys.argv[1]
cr = plistlib.load(open(os.path.join(app, "Contents/_CodeSignature/CodeResources"), "rb"))
sealed = set(cr.get("files", {})) | set(cr.get("files2", {}))
missing = []
for root, _dirs, files in os.walk(os.path.join(app, "Contents")):
    for f in files:
        rel = os.path.relpath(os.path.join(root, f), os.path.join(app, "Contents"))
        if rel in ("MacOS/PanGen", "Info.plist", "PkgInfo") or rel.startswith("_CodeSignature/"):
            continue
        if rel not in sealed:
            missing.append(rel)
if missing:
    print("SEAL CHECK FAILED, unsealed files:", *missing, sep="\n  ")
    sys.exit(1)
print(f"Seal check passed: {len(sealed)} sealed entries, no unsealed files.")
PYEOF

cd "$OUT"
rm -f "PanGen-Mac-$VERSION.zip"
zip -qr "PanGen-Mac-$VERSION.zip" PanGen.app
echo "Built $OUT/PanGen-Mac-$VERSION.zip"
shasum -a 256 "PanGen-Mac-$VERSION.zip" 2>/dev/null || sha256sum "PanGen-Mac-$VERSION.zip"
