#!/bin/bash
# usage: run.sh OUTPNG EXE -- PanGen 2.2.14 QA launch capture.
# Seed: the qa-g1 history (restored result cards) and a plain
# ui-state, so the window opens on Wallpaper with restored
# History, exactly as the 2.2.8 QA launch did.  The release's
# substance is the alpha solidify in the backend's logo swap
# (a verified cutout's faint elements, wearing the logo's own
# colours at partial alpha, stand back up; the defringe's
# halo stays gone), proven by the fixture suite; this capture
# proves the shipped binary starts healthy and reads 2.2.14.
# The solidify behaviour is pinned by the Python fixture
# suite and the C# source checks (LogoSolidify2214Tests), not
# by a capture: scripted navigation to the logo panel was not
# part of any kept QA harness, and faking coordinates would
# prove nothing.
set -u
OUT="$1"; EXE="$2"
ROOT="$HOME/workspace/local-wallpaper-generator"; QA="$ROOT/qa-g1-20261216"
export WINE_ROOT="$ROOT/.wine-test/runtime/usr" LD_LIBRARY_PATH="$ROOT/.wine-test/runtime/usr/lib/x86_64-linux-gnu:$ROOT/.wine-test/runtime/lib/x86_64-linux-gnu${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
SEEDDIR="$ROOT/.wine-test/solidify2214-seed"; rm -rf "$SEEDDIR"; mkdir -p "$SEEDDIR/app-data"
cat > "$SEEDDIR/app-data/ui-state.json" <<JSON
{"Version":1,"Settings":null,"Prompts":{},"X":0,"Y":0,"Width":3823,"Height":2128,"Maximized":false,"TrainingPromptDefaultMigrated":true,"Animations":true,"CompletionSound":false,"AutoDescribe":true,"StartWithEmptyPrompt":false,"ShowExplanations":true}
JSON
export MOCK_SEED_DIR="$SEEDDIR" MOCK_HISTORY_FILE="$QA/history.json" MOCK_THUMB_DIR="$QA/thumbs"
"$ROOT/.wine-test/run-main.sh" --exe "$EXE" --installed-name 'PanGen.exe' --out "$OUT" --dpi 96 --screen 3823x2128 --settle 10 --display 94 --prefix "$ROOT/.wine-test/prefix-e1" --install-dir "$ROOT/.wine-test/solidify2214-install"
