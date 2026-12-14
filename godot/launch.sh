#!/usr/bin/env bash
# Linux desktop launcher. Use the SDK's host even if a desktop shortcut pins an older .NET runtime.
set -euo pipefail
cd "$(dirname "$0")"
sdk=$(readlink -f "$(command -v dotnet)")
export DOTNET_ROOT="${sdk%/*}" DOTNET_ROOT_X64="${sdk%/*}"
binary=${GODOT_BIN:-}
if [[ -z $binary ]]; then
    for candidate in "$HOME"/.local/opt/godot-4.7.2-mono/Godot_v4.7.2-stable_mono_linux.x86_64 "$(command -v godot || true)"; do
        if [[ -x $candidate ]]; then binary=$candidate; break; fi
    done
fi
if [[ ! -x "$binary" ]] || [[ $("$binary" --version) != *mono* ]]; then
    echo "Set GODOT_BIN to the Godot 4.7.2 .NET executable." >&2
    exit 1
fi
if [[ ${1:-} != --no-build ]]; then
    "$sdk" build BlitzHost.csproj --nologo
else
    shift
fi
if [[ $# == 0 ]]; then set -- --editor; fi
exec "$binary" --path . "$@"
