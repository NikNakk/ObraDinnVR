#!/bin/bash
set -euo pipefail

GAME_PATH="${1:?Usage: scripts/macOS-Build.sh <path to ObraDinn.app or folder containing it>}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
# shellcheck source=macOS-Game.sh
source "$SCRIPT_DIR/macOS-Game.sh"

GAME_APP="$(dinn_game_app "$GAME_PATH")"
MANAGED="$GAME_APP/Contents/Resources/Data/Managed"

for tool in cmake clang++ mcs mono; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "Missing required tool: $tool" >&2
        exit 1
    fi
done

mkdir -p "$ROOT/bin" "$ROOT/build"
XR_SDK="$("$SCRIPT_DIR/macOS-Dependencies.sh" "$ROOT")"

cmake -S "$ROOT" -B "$ROOT/build/macos-x86_64" \
    -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_OSX_ARCHITECTURES=x86_64 \
    -DOPENXR_SDK_SOURCE="$XR_SDK"
cmake --build "$ROOT/build/macos-x86_64" --target DinnVRNative --parallel 4

mcs -nologo -noconfig -nostdlib -target:library -langversion:Latest -optimize+ -deterministic \
    -r:"$MANAGED/mscorlib.dll" \
    -r:"$MANAGED/System.dll" \
    -r:"$MANAGED/System.Core.dll" \
    -r:"$MANAGED/Assembly-CSharp.dll" \
    -r:"$MANAGED/UnityEngine.dll" \
    -r:"$MANAGED/UnityEngine.CoreModule.dll" \
    -r:"$MANAGED/UnityEngine.InputModule.dll" \
    -r:"$MANAGED/UnityEngine.ImageConversionModule.dll" \
    -r:"$MANAGED/UnityEngine.PhysicsModule.dll" \
    -r:"$MANAGED/UnityEngine.AudioModule.dll" \
    -r:"$MANAGED/UnityEngine.UIModule.dll" \
    -r:"$MANAGED/UnityEngine.UI.dll" \
    -r:"$MANAGED/Rewired_Core.dll" \
    -out:"$ROOT/bin/DinnVR.dll" \
    "$ROOT"/src/*.cs

mcs -nologo -target:exe -langversion:Latest -optimize+ -deterministic \
    -r:"$ROOT/bin/Mono.Cecil.dll" \
    -out:"$ROOT/bin/DinnVRSetup.exe" \
    "$ROOT/scripts/Weave.cs" "$ROOT/scripts/ShaderPatch.cs"

codesign --force --sign - "$ROOT/bin/libDinnVRNative.dylib"
echo "Build complete. Run scripts/macOS-Launch.sh or package with scripts/macOS-Package.sh."
