"""Test both ZIPs using the Godot .NET editor and an isolated game directory."""
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile

from build import ROOT, OUTPUT

BLITZCS = ROOT / "external/BlitzCS"


def check(command, cwd, expected, *, env=None, timeout=75, strict=True):
    result = subprocess.run(command, cwd=cwd, env=env, capture_output=True, text=True,
                            errors="replace", timeout=timeout)
    output = result.stdout + result.stderr
    errors = r"^(?:ERROR|SCRIPT ERROR|WARNING):" if strict else r"^(?:ERROR|SCRIPT ERROR):"
    if result.returncode or expected not in output or re.search(errors, output, re.MULTILINE):
        raise RuntimeError(f"{command}\n{output}")
    if expected:
        print(expected, flush=True)
    return output


def write_avi(path, width, height, frames):
    """Write an uncompressed 24-bit AVI at 4 frames per second, without needing ffmpeg."""
    def chunk(tag, data):
        return tag + struct.pack("<I", len(data)) + data + (b"\0" if len(data) % 2 else b"")

    def listing(kind, *chunks):
        return chunk(b"LIST", kind + b"".join(chunks))

    row = (width * 3 + 3) & ~3
    size = row * height
    avih = struct.pack("<10I4I", 250000, size * 4, 0, 0x10, frames, 0, 1, size, width, height, 0, 0, 0, 0)
    strh = b"vids" + b"DIB " + struct.pack("<IHHIIIIIIIIhhhh", 0, 0, 0, 0, 1, 4, 0, frames, size, 0xFFFFFFFF, 0,
                                           0, 0, width, height)
    strf = struct.pack("<IiiHHIIiiII", 40, width, height, 1, 24, 0, size, 0, 0, 0, 0)
    pixels = bytes([0, 0, 255] * width + [0] * (row - width * 3)) * height
    movi = listing(b"movi", *(chunk(b"00db", pixels) for _ in range(frames)))
    header = listing(b"hdrl", chunk(b"avih", avih), listing(b"strl", chunk(b"strh", strh), chunk(b"strf", strf)))
    Path(path).write_bytes(chunk(b"RIFF", b"AVI " + header + movi))


def write_local_nuget(godot, *directories):
    packages = Path(godot).resolve().parent / "GodotSharp/Tools/nupkgs"
    if not packages.is_dir():
        return
    config = (
        f'<configuration><packageSources><add key="GodotSharp" value="{packages}" />'
        '</packageSources></configuration>\n'
    )
    for directory in directories:
        (directory / "nuget.config").write_text(config, encoding="utf-8")


def stage_export_templates(godot_env):
    candidates = []
    if configured := os.getenv("BLITZ_EXPORT_TEMPLATES"):
        candidates.append(Path(configured))
    candidates.append(Path.home() / ".cache/blitzcs/godot-templates")
    if os.name == "nt":
        if appdata := os.environ.get("APPDATA"):
            candidates.append(Path(appdata) / "Godot/export_templates")
        dest_root = Path(godot_env["APPDATA"]) / "Godot/export_templates"
    else:
        xdg_data = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share"))
        candidates.append(xdg_data / "godot/export_templates")
        dest_root = Path(godot_env["XDG_DATA_HOME"]) / "godot/export_templates"

    source_root = next(
        (root for root in candidates if root.is_dir() and any(root.glob("4.7.2*"))),
        None,
    )
    if source_root is None:
        raise FileNotFoundError(
            "Godot 4.7.2 export templates not found. Set BLITZ_EXPORT_TEMPLATES or cache them under ~/.cache/blitzcs/godot-templates."
        )
    dest_root.mkdir(parents=True, exist_ok=True)
    for template_dir in source_root.glob("4.7.2*"):
        if template_dir.is_dir():
            shutil.copytree(template_dir, dest_root / template_dir.name, dirs_exist_ok=True)


def build(project):
    subprocess.run(["dotnet", "build", "--nologo"], cwd=project, check=True)


def verify(godot, sandbox):
    project = sandbox / "BlitzCS-Godot"
    installed = sandbox / "Existing Godot Project"
    with ZipFile(OUTPUT / "BlitzCS-Godot.zip") as archive:
        assert not any(name.endswith(".sh") for name in archive.namelist())
        archive.extractall(sandbox)
    with ZipFile(OUTPUT / "BlitzCS-Addon.zip") as archive:
        assert all(name == "Directory.Build.targets" or name.startswith("addons/blitzcs/")
                   for name in archive.namelist())
        archive.extractall(installed)

    game = sandbox / "External BASIC project"
    (game / "GFX").mkdir(parents=True)
    for source in (ROOT / "tests").glob("*.bb"):
        shutil.copy(source, game)
    shutil.copy(BLITZCS / "tests/Blitz3DCS.Audio.Tests/Fixtures/generated-tone.ogg", game / "tone.ogg")
    shutil.copy(BLITZCS / "tests/Blitz3DCS.Engine.Windows.Tests/Fixtures/tiny.png", game / "GFX/tiny.png")
    subprocess.run([sys.executable, ROOT / "tests/fixture.py", game / "triangle.b3d",
                    game / "GFX/tiny.dc"], check=True)

    (installed / "Existing.csproj").write_text(
        '<Project Sdk="Godot.NET.Sdk/4.7.2"><PropertyGroup>'
        '<TargetFramework>net10.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading>'
        '</PropertyGroup></Project>\n', encoding="utf-8")
    installed_config = (
        'config_version=5\n[application]\nconfig/name="Existing"\n'
        'run/main_scene="res://Existing.tscn"\nconfig/features=PackedStringArray("4.7", "C#")\n'
        '[dotnet]\nproject/assembly_name="Existing"\n[editor_plugins]\n'
        'enabled=PackedStringArray("res://addons/blitzcs/plugin.cfg")\n'
    )
    (installed / "project.godot").write_text(installed_config, encoding="utf-8")
    (installed / "Existing.tscn").write_text('[gd_scene format=3]\n[node name="Existing" type="Node"]\n',
                                            encoding="utf-8")
    write_local_nuget(godot, installed, project)
    godot_env = os.environ | {
        name: str(sandbox / "xdg" / name)
        for name in ("XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "APPDATA", "LOCALAPPDATA")
    }

    def smoke(expected, *args, cwd=project):
        return check([godot, "--headless", "--max-fps", "120", *args], cwd, expected, env=godot_env)

    shutil.copy(ROOT / "tests/MouseProbe.cs", installed)
    probe = (installed / "addons/blitzcs/BlitzGame.tscn").read_text(encoding="utf-8")
    (installed / "MouseProbe.tscn").write_text(
        probe.replace("addons/blitzcs/BlitzGame.cs", "MouseProbe.cs"), encoding="utf-8")
    build(installed)
    smoke("BlitzCS editor plugin ready", "--editor", "--quit-after", "300", cwd=installed)
    scene = "res://addons/blitzcs/BlitzGame.tscn"
    smoke("Godot mouse checks passed", "res://MouseProbe.tscn", "--", f"--blitz-main={game / 'mouse.bb'}", cwd=installed)
    smoke("BlitzCS imported", scene, "--", f"--blitz-import={game / 'runtime.bb'}", cwd=installed)
    smoke("Godot runtime checks passed", scene, cwd=installed)
    assert (installed / "project.godot").read_text(encoding="utf-8") == installed_config

    build(project)
    smoke("BlitzCS editor plugin ready", "--editor", "--quit-after", "300")
    catalog = sandbox / "catalog.json"
    smoke("BlitzCS command catalog written", "--", f"--blitz-catalog={catalog}")
    subprocess.run([sys.executable, BLITZCS / "scripts/command-parity.py", catalog,
                    "--output", OUTPUT / "parity.json"], check=True)
    smoke("4 flips, 2 sources", "--", "--blitz-limit=4")
    smoke("42", "--", f"--blitz-main={BLITZCS / 'samples/Hybrid/answer.bb'}")
    cube = smoke("120 flips, 1 sources", "--",
                 f"--blitz-main={BLITZCS / 'samples/ModernRuntime/cube.bb'}")
    assert "cube-triangles=12" in cube
    smoke("BlitzCS imported", "--", f"--blitz-import={game / 'runtime.bb'}")
    config = (project / "blitzcs.cfg").read_bytes()
    bad = game / "bad.bb"
    bad.write_text("MissingGodotCommand 1\n", encoding="utf-8")
    result = subprocess.run([godot, "--headless", "--", f"--blitz-import={bad}"],
                            cwd=project, env=godot_env, capture_output=True, text=True, timeout=30)
    assert result.returncode and "missinggodotcommand" in result.stderr.lower()
    assert (project / "blitzcs.cfg").read_bytes() == config
    smoke("Godot runtime checks passed", "--")
    for fixture in ("compat", "parity", "texture_lifetime"):
        markers = {"compat": "compat", "parity": "command parity", "texture_lifetime": "texture lifetime"}
        args = ["--blitz-memdiag"] if fixture == "texture_lifetime" else []
        log = smoke(f"Godot {markers[fixture]} checks passed", "--",
                    f"--blitz-main={game / (fixture + '.bb')}", *args)
        if args:
            counts = re.findall(r"label=flip(?:200|400) .* bufs=(\d+)", log)
            assert len(counts) == 2 and counts[0] == counts[1], log
    if shutil.which("ffmpeg") and shutil.which("ffprobe"):
        subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=16x12:r=4",
                        "-t", "5", "-c:v", "rawvideo", "-pix_fmt", "bgr24", game / "movie.avi"], check=True)
        smoke("Godot movie checks passed", "--", f"--blitz-main={game / 'movie.bb'}")
    # BlitzMovie must open a movie without ffmpeg too: the picture stays black and the game goes on.
    write_avi(game / "blitzmovie.avi", 16, 12, frames=8)
    log = check([godot, "--headless", "--max-fps", "120", "--", f"--blitz-main={game / 'blitzmovie.bb'}"],
                project, "Godot BlitzMovie checks passed", env=godot_env, strict=False)
    if not (shutil.which("ffmpeg") and shutil.which("ffprobe")):
        assert "need ffmpeg and ffprobe" in log, log

    if os.getenv("BLITZ_TEST_GPU") == "1":
        verify_gpu(godot, project, sandbox, game, godot_env)
    else:
        smoke("Godot frame stability checks passed", "--", f"--blitz-main={game / 'frame_stability.bb'}")

    if os.getenv("BLITZ_TEST_EXPORT") == "1":
        stage_export_templates(godot_env)
        preset, binary = ("Windows Desktop", "Game.exe") if os.name == "nt" else ("Linux", "Game.x86_64")
        directory = sandbox / "Export"
        directory.mkdir()
        data = directory / "BlitzData"
        smoke("BlitzCS compiled", "--", f"--blitz-bake={data}")
        check([godot, "--headless", "--export-release", preset, directory / binary],
              project, "", env=godot_env, timeout=180, strict=False)
        shutil.copytree(game / "GFX", data / "GFX")
        for name in ("tone.ogg", "triangle.b3d"):
            shutil.copy(game / name, data)
        run_binary = (
            directory / "Game.console.exe"
            if os.name == "nt" and (directory / "Game.console.exe").exists()
            else directory / binary
        )
        check([run_binary, "--headless"], directory, "Godot runtime checks passed")
    smoke("BlitzCS compiled", "--", f"--blitz-bake={game}")
    (game / "runtime.bb").unlink()
    (game / "state.bb").unlink()
    smoke("Godot runtime checks passed", "--", f"--blitz-program={game / 'game.blitz'}")
    assert not (game / "save.bin").exists() and not (project / "save.bin").exists()


def verify_gpu(godot, project, sandbox, game, godot_env):
    # Optional Linux GPU tests use Gamescope to keep input and display isolated.
    output = sandbox / "stability"
    output.mkdir()
    cases = [
        ("frame_stability", "frame stability", 60, [f"--blitz-telemetry={output / 'telemetry.csv'}",
                                                     f"--blitz-dump-frames={output / 'frame'}:1:80"]),
        ("animated_gpu", "animated mesh", 60, ["--blitz-profile"]),
        ("gpu_copy", "GPU copy", 60, []),
        ("vsync", "vsync", 0, []),
    ]
    for fixture, marker, fps, args in cases:
        common = [
            "--rendering-method", "mobile", "--rendering-driver", "vulkan",
            "--audio-driver", "Dummy", "--max-fps", str(fps),
        ]
        target = ["--", f"--blitz-main={game / (fixture + '.bb')}", *args]
        if os.name == "nt":
            command = [godot, *common, "--resolution", "640x480", "--windowed", *target]
        else:
            command = [
                "gamescope", "--backend", "headless", "-r", "60", "-W", "640", "-H", "480",
                "-w", "640", "-h", "480", "--",
                godot, "--display-driver", "x11", *common, *target,
            ]
        log = check(command, project, f"Godot {marker} checks passed", env=godot_env, strict=False)
        if fixture == "animated_gpu":
            assert re.search(r"animUploads=[1-9]|animUploads=0\.[1-9]", log)
    subprocess.run([sys.executable, ROOT / "tests/verify_frame_stability.py",
                    output / "telemetry.csv", output], check=True)


if __name__ == "__main__":
    godot = os.getenv("GODOT_BIN") or shutil.which("godot")
    if not godot:
        raise SystemExit("Set GODOT_BIN to the Godot .NET executable or put godot on PATH.")
    subprocess.run([sys.executable, ROOT / "scripts/build.py"], check=True)
    with tempfile.TemporaryDirectory() as tmp:
        verify(str(Path(godot).resolve()), Path(tmp))
    print("Godot integration checks passed")
