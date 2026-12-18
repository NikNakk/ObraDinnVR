#!/bin/bash
# Package by allowlist. Game data and generated files are never included.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
DIST="$ROOT/dist"
mkdir -p "$DIST"

VERSION="0.1.0"
TOP="ObraDinnVR-$VERSION-macOS"
NAME="$TOP.zip"
STAGE="$DIST/$TOP"
rm -rf "$STAGE" "$DIST/$NAME"

FILES=(
    "README.md" "THIRD_PARTY.md"
    "scripts/macOS-Launch.sh" "scripts/macOS-Game.sh"
    "bin/libDinnVRNative.dylib" "bin/DinnVR.dll" "bin/DinnVRSetup.exe" "bin/Mono.Cecil.dll"
    "licenses/JsonCpp.txt" "licenses/OpenXR-Apache-2.0.txt" "licenses/OpenXR-MIT.txt" "licenses/Mono.Cecil.txt"
)

for rel in "${FILES[@]}"; do
    mkdir -p "$STAGE/$(dirname "$rel")"
    cp "$ROOT/$rel" "$STAGE/$rel"
done

(cd "$DIST" && zip -qr "$NAME" "$TOP")
rm -rf "$STAGE"

SUM="$(shasum -a 256 "$DIST/$NAME" | awk '{print $1}')"
echo "$SUM  $NAME" > "$DIST/SHA256SUMS-macOS.txt"
echo "$DIST/$NAME  $SUM"
