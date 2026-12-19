#!/bin/bash
set -euo pipefail

GAME_PATH=""
PERCENT=80
STAGE_ONLY=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --game) GAME_PATH="$2"; shift 2 ;;
        --percent) PERCENT="$2"; shift 2 ;;
        --stage-only) STAGE_ONLY=1; shift ;;
        *) echo "Unknown option: $1" >&2; exit 1 ;;
    esac
done

if (( PERCENT < 40 || PERCENT > 125 )); then
    echo "Percent must be between 40 and 125." >&2
    exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
RUN="$ROOT/run"
BIN="$ROOT/bin"
STAMP="ObraDinnVR-0.1.0-macOS"
# shellcheck source=macOS-Game.sh
source "$SCRIPT_DIR/macOS-Game.sh"

for f in DinnVRSetup.exe DinnVR.dll libDinnVRNative.dylib Mono.Cecil.dll; do
    if [[ ! -f "$BIN/$f" ]]; then
        echo "Missing bin/$f. Run scripts/macOS-Build.sh first or extract the macOS release." >&2
        exit 1
    fi
done

confirm_copy() {
    local app="$1/ObraDinnVR.app"
    local -a files=(
        "Contents/MacOS/ObraDinn"
        "Contents/Resources/Data/globalgamemanagers"
        "Contents/Resources/Data/globalgamemanagers.assets"
        "Contents/Resources/Data/Managed/DinnVR.dll"
        "Contents/Plugins/DinnVRNative.bundle/Contents/MacOS/DinnVRNative"
    )
    local -a expected=(
        "E194BE823ED838B084F4DC03DD37B60F7BC41B96148838C328C8359D9D980B3F"
        "8D96466E8702D809F8C07B4FE34C6171B3D9BD3BABCCB24F1ACB99A7EC4384D7"
        "9FE5E86E96C7001499149803D915EFE9EA12B34F5E58CCDCB150D577E39AFA53"
        "$(dinn_hash "$BIN/DinnVR.dll")"
        "$(dinn_hash "$BIN/libDinnVRNative.dylib")"
    )
    local i
    for ((i = 0; i < ${#files[@]}; i++)); do
        local installed="$app/${files[$i]}"
        if [[ ! -f "$installed" || "$(dinn_hash "$installed")" != "${expected[$i]}" ]]; then
            echo "Unexpected VR file ${files[$i]}. Rename the run folder and launch again (keep saves/)." >&2
            exit 1
        fi
    done
    if [[ ! -f "$app/Contents/Resources/Data/Managed/Assembly-CSharp.dll" ]]; then
        echo "Missing woven Assembly-CSharp.dll." >&2
        exit 1
    fi
}

if [[ -f "$RUN/ready.txt" ]]; then
    if [[ "$(head -n 1 "$RUN/ready.txt")" != "$STAMP" ]]; then
        echo "A different installation uses this folder. Extract to a fresh folder." >&2
        exit 1
    fi
    confirm_copy "$RUN"
else
    if [[ -e "$RUN" ]]; then
        echo "The run folder already exists. Rename the old run folder and launch again." >&2
        exit 1
    fi
    if [[ -z "$GAME_PATH" ]]; then
        read -r -p "Path to ObraDinn.app (or folder containing it): " GAME_PATH
    fi
    GAME_APP="$(dinn_game_app "$GAME_PATH")"
    GAME_DIR="$(dirname "$GAME_APP")"
    case "$ROOT/" in
        "$GAME_DIR/"*) echo "Extract the mod outside the game installation." >&2; exit 1 ;;
    esac

    STAGE="$ROOT/run-setup-$$"
    mkdir -p "$STAGE"
    echo "Cloning ObraDinn.app for VR..."
    cp -cR "$GAME_APP" "$STAGE/ObraDinnVR.app" 2>/dev/null || cp -R "$GAME_APP" "$STAGE/ObraDinnVR.app"

    DATA="$STAGE/ObraDinnVR.app/Contents/Resources/Data"
    cp "$BIN/DinnVR.dll" "$DATA/Managed/DinnVR.dll"
    mono "$BIN/DinnVRSetup.exe" \
        "$GAME_APP/Contents/Resources/Data/Managed/Assembly-CSharp.dll" \
        "$BIN/DinnVR.dll" \
        "$DATA/Managed/Assembly-CSharp.dll" \
        "$GAME_APP/Contents/Resources/Data/globalgamemanagers.assets" \
        "$DATA/globalgamemanagers.assets"

    BUNDLE="$STAGE/ObraDinnVR.app/Contents/Plugins/DinnVRNative.bundle"
    mkdir -p "$BUNDLE/Contents/MacOS" "$STAGE/ObraDinnVR.app/Contents/Frameworks/MonoEmbedRuntime/osx"
    cp "$BIN/libDinnVRNative.dylib" "$BUNDLE/Contents/MacOS/DinnVRNative"
    cat <<'PLIST' > "$BUNDLE/Contents/Info.plist"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>DinnVRNative</string>
  <key>CFBundleIdentifier</key><string>com.obradinnvr.native</string>
  <key>CFBundlePackageType</key><string>BNDL</string>
  <key>CFBundleVersion</key><string>1</string>
</dict>
</plist>
PLIST
    ln -sf "../../../Plugins/DinnVRNative.bundle/Contents/MacOS/DinnVRNative" \
        "$STAGE/ObraDinnVR.app/Contents/Frameworks/MonoEmbedRuntime/osx/libDinnVRNative.dylib"

    /usr/libexec/PlistBuddy -c "Set :CFBundleIdentifier co.3909.ObraDinnVR" "$STAGE/ObraDinnVR.app/Contents/Info.plist"
    /usr/libexec/PlistBuddy -c "Set :CFBundleName ObraDinnVR" "$STAGE/ObraDinnVR.app/Contents/Info.plist"
    printf '653530\n' > "$STAGE/steam_appid.txt"

    confirm_copy "$STAGE"
    printf '%s\n' "$STAMP" > "$STAGE/ready.txt"
    mv "$STAGE" "$RUN"
fi

PLAY="$ROOT/saves/play"
if [[ ! -d "$PLAY" ]]; then
    mkdir -p "$PLAY"
    DESKTOP_SAVES="$HOME/Library/Application Support/co.3909.ObraDinn"
    if [[ -d "$DESKTOP_SAVES" ]]; then
        shopt -s nullglob
        for save in "$DESKTOP_SAVES"/ObraDinnSave-P*.txt; do
            cp "$save" "$PLAY/"
        done
        shopt -u nullglob
    fi
fi

mkdir -p "$ROOT/logs"
if (( STAGE_ONLY == 1 )); then
    echo "Verified Obra Dinn VR (macOS). Ready to launch."
    exit 0
fi

# Resolve matching macos-x86_64 Monado client if the active runtime points to macos-arm64
if [[ -n "${OBRADINN_XR_RUNTIME_JSON:-}" ]]; then
    export XR_RUNTIME_JSON="$OBRADINN_XR_RUNTIME_JSON"
else
    SVC_BIN="$(/usr/libexec/PlistBuddy -c 'Print :ProgramArguments:0' "$HOME/Library/LaunchAgents/org.freedesktop.monado.service.plist" 2>/dev/null || true)"
    X64_JSON="${SVC_BIN%/macos-arm64/bin/monado-service}/macos-x86_64/share/openxr/1/openxr_monado.json"
    if [[ -f "$X64_JSON" ]]; then
        export XR_RUNTIME_JSON="$X64_JSON"
    elif [[ -n "${XR_RUNTIME_JSON:-}" && -f "${XR_RUNTIME_JSON/macos-arm64/macos-x86_64}" ]]; then
        export XR_RUNTIME_JSON="${XR_RUNTIME_JSON/macos-arm64/macos-x86_64}"
    fi
fi

export DINNVR_PERCENT="$PERCENT"
export DINNVR_TEST="${DINNVR_TEST:-0}"
export DINNVR_HARDWARE_CHECK="${DINNVR_HARDWARE_CHECK:-0}"
cd "$RUN"
exec "$RUN/ObraDinnVR.app/Contents/MacOS/ObraDinn" \
    -force-metal \
    -screen-fullscreen 0 \
    -screen-width 640 \
    -screen-height 360 \
    -logFile "$ROOT/logs/Unity.log" \
    freefps log
