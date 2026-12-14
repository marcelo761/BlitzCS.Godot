#!/usr/bin/env bash
# Package a relocatable Godot .NET project and the add-on's managed dependencies.
set -euo pipefail
cd "$(dirname "$0")/.."
root="$PWD"
out="$root/artifacts"
src="$root/godot"
if [[ ! -f external/BlitzCS/src/BlitzCS.Compiler/BlitzCS.Compiler.csproj ]]; then
    echo "BlitzCS is missing. Run: git submodule update --init" >&2
    exit 1
fi
mkdir -p "$out"
dotnet build "$src/BlitzHost.csproj" --nologo
bin="$src/.godot/mono/temp/bin/Debug"
stage=$(mktemp -d "$out/.stage-XXXXXX")
trap 'rm -rf -- "$stage"' EXIT
project="$stage/BlitzCS-Godot"
addon="$project/addons/blitzcs"
mkdir -p "$addon/lib" "$project/demo" "$project/licenses"
cp "$src"/{launch.sh,export-linux.sh,BlitzHost.csproj,BlitzHost.sln,Main.tscn,project.godot,export_presets.cfg} "$project/"
grep -vFx "addons/blitzcs/lib/" "$src/.gitignore" > "$project/.gitignore"
cp "$src"/demo/*.bb "$project/demo/"
cp "$src"/addons/blitzcs/{*.cs,BlitzCS.props,plugin.cfg} "$addon/"
cp "$bin"/{Blitz3DCS.Audio,Blitz3DCS.Engine,Blitz3DCS.Runtime,BlitzCS.LegacyRuntime,BlitzCS.Compiler,BlitzCS.NativeInterop,Microsoft.CodeAnalysis,Microsoft.CodeAnalysis.CSharp}.dll "$addon/lib/"
touch "$addon/lib/.gdignore"
cp LICENSE NOTICE THIRD_PARTY_NOTICES.md "$project/"
cp licenses/roslyn-{MIT.txt,ThirdPartyNotices.rtf} "$project/licenses/"
cp README.md "$project/README.md"
(cd "$stage" && zip -qr BlitzCS-Godot.zip BlitzCS-Godot)
mv "$stage/BlitzCS-Godot.zip" "$out/"
echo "$out/BlitzCS-Godot.zip"
