#!/usr/bin/env bash
# Build "PanGen.exe" (program + GUI installer + uninstaller in one
# self-contained binary), copy it out as PanGen-Setup-2.2.14.exe, and pack
# PanGen-2.2.14.zip (the same file set the old ZIP had, under PanGen/).
# VERSION here must match Logic.Version in Logic.cs; the C# tests pin it.
#
# Rerun this any time the app changes: the embedded payload is rebuilt from
# whatever app/wallpaper_app.py, *.bat, *.ps1 and README.md exist right now.
#   ~/workspace/local-wallpaper-generator/windows/build.sh
set -euo pipefail
VERSION="2.2.14"

WIN="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$(dirname "$WIN")"
DOTNET="${DOTNET:-$HOME/dotnet/dotnet}"
[ -x "$DOTNET" ] || DOTNET="$(command -v dotnet)"

# The verified NuGet / Windows packs cache on this VM.
if [ -d /home/hatch/tmp_dotnet ]; then export HOME=/home/hatch/tmp_dotnet; fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

[ -f "$WIN/icon.ico" ] || python3 "$WIN/make_icon.py"

python3 - "$PROJECT" "$WIN/payload.zip" <<'PY'
import sys, zipfile
from pathlib import Path
project, out = Path(sys.argv[1]), Path(sys.argv[2])
files = [project / "app" / "wallpaper_app.py"]
files += sorted(project.glob("*.bat")) + sorted(project.glob("*.ps1"))
for doc in ("README.md", "CHANGELOG.md"):
    if (project / doc).exists():
        files.append(project / doc)
missing = [f for f in files if not f.exists()]
if missing:
    sys.exit(f"payload file missing: {missing}")
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for f in files:
        z.write(f, f.relative_to(project).as_posix())
print("payload.zip:")
with zipfile.ZipFile(out) as z:
    for i in z.infolist():
        print(f"  {i.filename}  {i.file_size} bytes")
PY

"$DOTNET" publish "$WIN/LocalGenerator.csproj" -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$WIN/publish"

mkdir -p "$PROJECT/../your_files"
cp "$WIN/publish/PanGen.exe" "$PROJECT/PanGen.exe"
cp "$WIN/publish/PanGen.exe" "$PROJECT/../your_files/PanGen-Setup-$VERSION.exe"
cp "$WIN/publish/PanGen.exe" "$PROJECT/../your_files/PanGen-Setup.exe"

# PanGen ZIP: the built exe plus the program files and source, under one
# PanGen/ folder.  No models, no output, no build directories, no
# old-name launchers.
python3 - "$PROJECT" "$PROJECT/../your_files/PanGen-$VERSION.zip" <<'PYEOF'
import sys, zipfile
from pathlib import Path
project, out = Path(sys.argv[1]), Path(sys.argv[2])
files = [project / "PanGen.exe", project / "app" / "wallpaper_app.py", project / "README.md"]
if (project / "CHANGELOG.md").exists():
    files.append(project / "CHANGELOG.md")
files += sorted(project.glob("*.bat")) + sorted(project.glob("*.ps1"))
files += sorted((project / "tests").glob("*.py"))
win = project / "windows"
files += sorted(win.glob("*.cs")) + sorted(win.glob("*.csproj"))
files += [win / "build.sh", win / "icon.ico", win / "icon.png", win / "make_icon.py",
          win / "pangen-complete-sizzle.wav"]
files += sorted((win / "tests").glob("*.cs")) + sorted((win / "tests").glob("*.csproj"))
missing = [f for f in files if not f.exists()]
if missing:
    sys.exit(f"PanGen ZIP file missing: {missing}")
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for f in files:
        z.write(f, "PanGen/" + f.relative_to(project).as_posix())
    z.writestr("PanGen/output/.gitkeep", "")
print(f"PanGen ZIP: {out.name}")
with zipfile.ZipFile(out) as z:
    for i in z.infolist():
        print(f"  {i.filename}  {i.file_size} bytes")
PYEOF

cp "$PROJECT/../your_files/PanGen-$VERSION.zip" "$PROJECT/../your_files/PanGen.zip"
file "$PROJECT/PanGen.exe"
ls -lh "$PROJECT/PanGen.exe" "$PROJECT/../your_files/PanGen-Setup-$VERSION.exe" "$PROJECT/../your_files/PanGen-Setup.exe" "$PROJECT/../your_files/PanGen-$VERSION.zip" "$PROJECT/../your_files/PanGen.zip"
sha256sum "$PROJECT/PanGen.exe" "$PROJECT/../your_files/PanGen-Setup-$VERSION.exe" "$PROJECT/../your_files/PanGen-Setup.exe" "$PROJECT/../your_files/PanGen-$VERSION.zip" "$PROJECT/../your_files/PanGen.zip"
