#!/usr/bin/env bash
# Export the current project and its selected BlitzBasic program for Linux x64.
set -euo pipefail
if [[ $# -lt 1 || $# -gt 2 ]]; then
    echo 'Usage: ./export-linux.sh NEW_DIRECTORY [MAIN.bb]' >&2
    exit 2
fi
out=$(realpath -m -- "$1")
source_args=()
if [[ $# == 2 ]]; then source_args+=("--blitz-main=$(realpath -e -- "$2")"); fi
cd "$(dirname "$0")"
if [[ $out == "$PWD"/* ]]; then
    echo "Choose a new folder outside the Godot project." >&2
    exit 1
fi
mkdir -p -- "$(dirname "$out")"
mkdir -- "$out"
./launch.sh --headless -- "${source_args[@]}" "--blitz-bake=$out/BlitzData"
./launch.sh --no-build --headless --export-release Linux "$out/Game.x86_64"
test -x "$out/Game.x86_64"
test -s "$out/Game.pck"
test -s "$out/data_BlitzHost_linuxbsd_x86_64/BlitzHost.dll"
echo "Copy the game's assets to $out/BlitzData with their original relative paths."
echo "Run $out/Game.x86_64"
