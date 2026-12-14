#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
repo="$PWD"
blitzcs="$repo/external/BlitzCS"
bash scripts/build.sh
testdir=$(mktemp -d)
trap 'rm -rf -- "$testdir"' EXIT
unzip -q artifacts/BlitzCS-Godot.zip -d "$testdir"
game="$testdir/external project"
mkdir -p "$game/GFX"
cp tests/*.bb "$game/"
cp "$blitzcs"/tests/Blitz3DCS.Audio.Tests/Fixtures/generated-tone.ogg "$game/tone.ogg"
cp "$blitzcs"/tests/Blitz3DCS.Engine.Windows.Tests/Fixtures/tiny.png "$game/GFX/tiny.png"
python3 tests/fixture.py "$game/triangle.b3d" "$game/GFX/tiny.dc"
cd "$testdir/BlitzCS-Godot"

run_test() {
    local marker=$1
    shift
    timeout 75 ./launch.sh --no-build --headless --max-fps 120 "$@" >"$testdir/log" 2>&1 || {
        cat "$testdir/log"; return 1;
    }
    if grep -E '^(ERROR|SCRIPT ERROR|WARNING):' "$testdir/log" || ! grep -F "$marker" "$testdir/log"; then
        cat "$testdir/log"
        return 1
    fi
}

dotnet build BlitzHost.sln --nologo
run_test "BlitzCS editor plugin ready" --editor --quit-after 5
run_test "BlitzCS command catalog written" -- "--blitz-catalog=$testdir/catalog.json"
python3 "$blitzcs/scripts/command-parity.py" "$testdir/catalog.json" --output "$repo/artifacts/parity.json"
run_test "4 flips, 2 sources" -- --blitz-limit=4
run_test "42" -- "--blitz-main=$blitzcs/samples/Hybrid/answer.bb"
run_test "120 flips, 1 sources" -- "--blitz-main=$blitzcs/samples/ModernRuntime/cube.bb"
grep -Fx 'cube-triangles=12' "$testdir/log"
run_test "BlitzCS imported" -- "--blitz-import=$game/runtime.bb"
cp blitzcs.cfg "$testdir/good.cfg"
printf 'MissingGodotCommand 1\n' >"$game/bad.bb"
if timeout 30 ./launch.sh --no-build --headless -- "--blitz-import=$game/bad.bb" >"$testdir/log" 2>&1; then
    echo "An invalid program replaced a valid import" >&2
    exit 1
fi
grep -iF "missinggodotcommand" "$testdir/log"
cmp blitzcs.cfg "$testdir/good.cfg"
run_test 'Godot runtime checks passed' --
grep -F "3 flips, 2 sources" "$testdir/log"
run_test 'Godot compat checks passed' -- "--blitz-main=$game/compat.bb"
run_test 'Godot command parity checks passed' -- "--blitz-main=$game/parity.bb"
run_test "Godot texture lifetime checks passed" -- "--blitz-main=$game/texture_lifetime.bb" --blitz-memdiag
before=$(sed -nE 's/.*label=flip200 .* bufs=([0-9]+).*/\1/p' "$testdir/log")
after=$(sed -nE 's/.*label=flip400 .* bufs=([0-9]+).*/\1/p' "$testdir/log")
if [[ -z "$before" || "$before" != "$after" ]]; then
    cat "$testdir/log"
    echo "Model cycles changed the buffer count from $before to $after" >&2
    exit 1
fi
if command -v ffmpeg >/dev/null && command -v ffprobe >/dev/null; then
    ffmpeg -v error -f lavfi -i color=c=red:s=16x12:r=4 -t 5 -c:v rawvideo -pix_fmt bgr24 "$game/movie.avi"
    run_test 'Godot movie checks passed' -- "--blitz-main=$game/movie.bb"
fi
if command -v gamescope >/dev/null 2>&1 && python3 -c "import PIL" >/dev/null 2>&1; then
    # Runs on an isolated headless gamescope display, never on the desktop session.
    gpu_test() {
        local marker=$1 maxfps=$2
        shift 2
        timeout 75 gamescope --backend headless -r 60 -W 640 -H 480 -w 640 -h 480 -- \
            ./launch.sh --no-build --display-driver x11 --rendering-method mobile --rendering-driver vulkan \
            --audio-driver Dummy --max-fps "$maxfps" -- "$@" >"$testdir/log" 2>&1 || {
                cat "$testdir/log"; return 1;
            }
        if grep -E '^(ERROR|SCRIPT ERROR):' "$testdir/log" || ! grep -F "$marker" "$testdir/log"; then
            cat "$testdir/log"; return 1
        fi
    }
    mkdir -p "$testdir/stability"
    gpu_test 'Godot frame stability checks passed' 60 \
        "--blitz-main=$game/frame_stability.bb" \
        "--blitz-telemetry=$testdir/stability/telemetry.csv" \
        "--blitz-dump-frames=$testdir/stability/frame:1:80"
    python3 "$repo/tests/verify_frame_stability.py" "$testdir/stability/telemetry.csv" "$testdir/stability"
    gpu_test 'Godot animated mesh checks passed' 60 "--blitz-main=$game/animated_gpu.bb" --blitz-profile
    grep -Eq 'animUploads=[1-9]|animUploads=0\.[1-9]' "$testdir/log"
    gpu_test 'Godot GPU copy checks passed' 60 "--blitz-main=$game/gpu_copy.bb"
    gpu_test 'Godot vsync checks passed' 0 "--blitz-main=$game/vsync.bb"
elif [[ ${BLITZ_TEST_GPU:-0} == 1 ]]; then
    echo "BLITZ_TEST_GPU=1 requested but gamescope or Pillow is missing" >&2
    exit 1
else
    run_test 'Godot frame stability checks passed' -- "--blitz-main=$game/frame_stability.bb"
fi
if [[ ${BLITZ_TEST_EXPORT:-0} == 1 ]]; then
    timeout 180 ./export-linux.sh "$testdir/export" >"$testdir/log" 2>&1 || { cat "$testdir/log"; exit 1; }
    if grep -E '^(ERROR|SCRIPT ERROR):' "$testdir/log"; then exit 1; fi
    cp -R "$game"/{GFX,tone.ogg,triangle.b3d} "$testdir/export/BlitzData/"
    timeout 40 "$testdir/export/Game.x86_64" --headless >"$testdir/log" 2>&1 || { cat "$testdir/log"; exit 1; }
    grep -F "Godot runtime checks passed" "$testdir/log"
    grep -F "3 flips)" "$testdir/log"
fi
run_test "BlitzCS compiled" -- "--blitz-bake=$game"
rm "$game/runtime.bb" "$game/state.bb"
run_test 'Godot runtime checks passed' -- "--blitz-program=$game/game.blitz"
test ! -e "$game/save.bin"
test ! -e save.bin
echo "Godot integration checks passed"
