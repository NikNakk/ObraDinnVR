#!/bin/bash
# Shared by the macOS build and launcher scripts.

dinn_hash() {
    shasum -a 256 "$1" | awk '{print toupper($1)}'
}

dinn_game_app() {
    local selected="$1"
    selected="${selected%\"}"
    selected="${selected#\"}"
    selected="${selected%/}"
    if [[ -z "$selected" ]]; then
        echo "Select ObraDinn.app or the folder containing it." >&2
        return 1
    fi
    if [[ -d "$selected/ObraDinn.app" ]]; then
        selected="$selected/ObraDinn.app"
    fi
    if [[ ! -d "$selected/Contents/Resources/Data" ]]; then
        echo "Missing ObraDinn.app at $selected." >&2
        return 1
    fi

    local -a files=(
        "Contents/MacOS/ObraDinn"
        "Contents/Resources/Data/globalgamemanagers"
        "Contents/Resources/Data/globalgamemanagers.assets"
        "Contents/Resources/Data/Managed/Assembly-CSharp.dll"
    )
    local -a hashes=(
        "E194BE823ED838B084F4DC03DD37B60F7BC41B96148838C328C8359D9D980B3F"
        "8D96466E8702D809F8C07B4FE34C6171B3D9BD3BABCCB24F1ACB99A7EC4384D7"
        "7628CE7734BA41F0D6A7C012AFE66F8B38B6DF185878D4E502652BCD44276537"
        "6CF74E317B6A8298CDE385698CE05EB03B54BA102FBA1FF469D488F3321C8D79"
    )

    local i
    for ((i = 0; i < ${#files[@]}; i++)); do
        local full="$selected/${files[$i]}"
        if [[ ! -f "$full" ]]; then
            echo "Missing ${files[$i]}. Select a complete macOS game installation." >&2
            return 1
        fi
        if [[ "$(dinn_hash "$full")" != "${hashes[$i]}" ]]; then
            echo "Unsupported file ${files[$i]}. This version requires the unmodified macOS 1.2.122 build." >&2
            return 1
        fi
    done
    echo "$selected"
}
