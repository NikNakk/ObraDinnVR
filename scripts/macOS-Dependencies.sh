#!/bin/bash
# Build-time downloads only. Reuse an existing verified download for offline rebuilds.
set -euo pipefail

ROOT="${1:?Pass repository root}"
DEPS="$ROOT/build/deps"
mkdir -p "$DEPS" "$ROOT/bin"

get_archive() {
    local file="$1" url="$2" digest="$3"
    local path="$DEPS/$file"
    if [[ ! -f "$path" ]]; then
        curl -fsSL "$url" -o "$path"
    fi
    local actual
    actual="$(shasum -a 256 "$path" | awk '{print toupper($1)}')"
    if [[ "$actual" != "$digest" ]]; then
        echo "Unexpected SHA-256 for $path (got $actual, expected $digest)." >&2
        exit 1
    fi
}

PIN="64f2b37c8c6da3d83c9b4d11865ba1fb752cb8ec"
get_archive "OpenXR-SDK-1.1.60.zip" \
    "https://codeload.github.com/KhronosGroup/OpenXR-SDK/zip/$PIN" \
    "2F1B95799D0D70C8CFC7D1A477804F083B9AD90802AAF8E86ABE357627BF19E5"
get_archive "mono.cecil.0.11.6.nupkg" \
    "https://api.nuget.org/v3-flatcontainer/mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg" \
    "D2A23832AAA948BA9A01ACC42B5726E34C5F995958F1B30D45C0E7C70B3A72D5"

if [[ ! -f "$DEPS/OpenXR-SDK-$PIN/CMakeLists.txt" ]]; then
    unzip -qo "$DEPS/OpenXR-SDK-1.1.60.zip" -d "$DEPS"
fi
unzip -joq "$DEPS/mono.cecil.0.11.6.nupkg" "lib/net40/Mono.Cecil.dll" -d "$ROOT/bin"
echo "$DEPS/OpenXR-SDK-$PIN"
