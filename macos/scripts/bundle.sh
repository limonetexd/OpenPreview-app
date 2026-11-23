#!/bin/bash
# Builds OpenPreview.app. Usage: [SCRATCH=.build-x] [OUT=build-x] scripts/bundle.sh [debug|release]
# SCRATCH/OUT let several people build in parallel without sharing a build directory.
set -euo pipefail
cd "$(dirname "$0")/.."
CONFIG="${1:-release}"
SCRATCH="${SCRATCH:-.build}"
OUT="${OUT:-build}"
swift build -c "$CONFIG" --scratch-path "$SCRATCH"
BIN="$(swift build -c "$CONFIG" --scratch-path "$SCRATCH" --show-bin-path)/OpenPreview"
APP="$OUT/OpenPreview.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/OpenPreview"
python3 -I scripts/make_info_plist.py "$APP/Contents/Info.plist"
printf 'APPL????' > "$APP/Contents/PkgInfo"
codesign --force --sign - "$APP" >/dev/null 2>&1 || true
echo "$APP"
