"""Check BlitzBasic through Godot's native editor surfaces and play path.

Packages the addon, installs it into a new project with the fixtures in tests/native, then runs:
1. the editor with a probe plugin that opens .bb files in the Script workspace, validates them,
   saves one, and plays a scene through EditorInterface.PlayCustomScene;
2. the same scene as a plain game run.
Godot runs with private XDG/APPDATA directories, so the user's editor settings stay untouched.
"""
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile

import build

FIXTURES = build.ROOT / "tests/native"
# Errors the fixtures cause on purpose: a runtime error, a runaway loop and a program-only command.
EXPECTED_ERRORS = (
    re.compile(r"^ERROR: BlitzBehaviour /root/Behaviour/Bad: .*bad_runtime\.bb\(3\)"),
    re.compile(r"^ERROR: BlitzBehaviour /root/Behaviour/Loop: A BASIC loop ran for more than 5 seconds"),
    re.compile(r"^ERROR: BlitzBehaviour /root/Behaviour/Program: .*program_only\.bb\(2,"),
)


# Godot .NET prints this when a headless editor plays a scene in any C# project, even one without
# BlitzCS (checked with 4.7.2 on Linux and Windows and 4.8 on Windows; 4.8 renamed p_I to
# p_element). A GDScript-only project does not print it.
EDITOR_PLAY_ERROR = re.compile(r'^ERROR: Condition "p_(?:I|element)->data != this" is true\. Returning: false$')


def run(godot, project, env, expected, *args, timeout, allowed=EXPECTED_ERRORS):
    result = subprocess.run([godot, "--headless", *args], cwd=project, env=env, capture_output=True,
                            text=True, errors="replace", timeout=timeout)
    output = result.stdout + result.stderr
    unexpected = [line for line in output.splitlines()
                  if re.match(r"^(?:ERROR|SCRIPT ERROR|WARNING):", line)
                  and not any(pattern.match(line) for pattern in allowed)]
    if result.returncode or expected not in output or unexpected:
        raise RuntimeError(f"{args}\nexit={result.returncode}\nunexpected={unexpected}\n{output}")
    print(expected, flush=True)
    return output


def sdk_version(godot):
    """Godot .NET ships its own Godot.NET.Sdk package next to the executable; use the same version."""
    packages = Path(godot).resolve().parent / "GodotSharp/Tools/nupkgs"
    found = sorted(packages.glob("Godot.NET.Sdk.*.nupkg"))
    if not found:
        return "4.7.2", None
    return found[-1].name.removeprefix("Godot.NET.Sdk.").removesuffix(".nupkg"), packages


def install(sandbox, godot):
    build.OUTPUT = sandbox / "artifacts"
    build.main()
    project = sandbox / "Native Project"
    with ZipFile(build.OUTPUT / "BlitzCS-Addon.zip") as archive:
        archive.extractall(project)
    probe = project / "addons/native_probe"
    probe.mkdir(parents=True)
    shutil.copy(FIXTURES / "probe/NativeProbe.cs", probe / "NativeProbe.cs")
    (probe / "plugin.cfg").write_text('[plugin]\nname="Native probe"\ndescription=""\nauthor=""\n'
                                      'version="1"\nscript="NativeProbe.cs"\n', encoding="utf-8")
    version, packages = sdk_version(godot)
    if packages:
        # The same package source the Godot editor registers, kept local to the test project.
        (project / "nuget.config").write_text(
            f'<configuration><packageSources><add key="GodotSharp" value="{packages}" />'
            '</packageSources></configuration>\n', encoding="utf-8")
    (project / "Native.csproj").write_text(
        f'<Project Sdk="Godot.NET.Sdk/{version}"><PropertyGroup>'
        '<TargetFramework>net10.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading>'
        '<ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>\n', encoding="utf-8")
    (project / "project.godot").write_text(
        'config_version=5\n[application]\nconfig/name="Native"\n'
        'config/features=PackedStringArray("4.7", "C#")\n'
        '[dotnet]\nproject/assembly_name="Native"\n'
        '[editor]\nrun/main_run_args="--headless"\n'
        '[editor_plugins]\n'
        'enabled=PackedStringArray("res://addons/blitzcs/plugin.cfg")\n', encoding="utf-8")
    subprocess.run(["dotnet", "build", "--nologo", "-v", "q"], cwd=project, check=True)
    return project


def verify(godot, sandbox):
    project = install(sandbox, godot)
    # Linux reads the XDG directories; Windows reads APPDATA and LOCALAPPDATA.
    env = os.environ | {name: str(sandbox / "xdg" / name) for name in
                        ("XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "APPDATA", "LOCALAPPDATA")}
    for name in ("spin.bb", "bad_runtime.bb", "loop.bb", "program_only.bb", "broken.bb", "Behaviour.tscn", "NativeChecks.cs"):
        shutil.copy(FIXTURES / name, project / name)
    shutil.copytree(FIXTURES / "legacy_game", project / "legacy_game")
    (project / "blitzcs.cfg").write_text('[game]\n\nsource="res://legacy_game/main.bb"\n', encoding="utf-8")
    (project / "legacy.bb").write_bytes(b"; caf\xe9 in Latin-1\r\nFunction OnReady()\r\nEnd Function\r\n")
    subprocess.run(["dotnet", "build", "--nologo", "-v", "q"], cwd=project, check=True)
    # The first editor start has no global class cache yet: the editor registers the .bb loader
    # only after it updates global classes. Opening a scene with .bb sources in that session must
    # still work, as it does for a user who installs the addon and opens their scene right away.
    assert not (project / ".godot/global_script_class_cache.cfg").exists()
    run(godot, project, env, "BlitzCS editor plugin ready", "--editor", "res://Behaviour.tscn",
        "--quit-after", "300", timeout=180)
    run(godot, project, env, "BlitzCS editor plugin ready", "--editor", "--quit-after", "300", timeout=180)
    config = (project / "project.godot").read_text(encoding="utf-8")
    (project / "project.godot").write_text(config.replace(
        '"res://addons/blitzcs/plugin.cfg"', '"res://addons/blitzcs/plugin.cfg", "res://addons/native_probe/plugin.cfg"'),
        encoding="utf-8")
    editor = run(godot, project, env, "Native editor checks passed", "--editor", timeout=300,
                 allowed=(*EXPECTED_ERRORS, EDITOR_PLAY_ERROR))
    # The probe already checks the played scene through user://native_result.txt. Only Linux
    # forwards the played game's stdout to the editor's; on Windows the game runs without a console.
    if sys.platform != "win32":
        assert "spin ready: Cube marker x=7" in editor, editor
    game = run(godot, project, env, "Native behaviour checks passed", "res://Behaviour.tscn", timeout=120)
    assert "spin ready: Cube marker x=7" in game and "spin yaw=90" in game, game


if __name__ == "__main__":
    godot = os.getenv("GODOT_BIN") or shutil.which("godot")
    if not godot:
        raise SystemExit("Set GODOT_BIN to the Godot .NET executable or put godot on PATH.")
    with tempfile.TemporaryDirectory() as tmp:
        verify(godot, Path(tmp))
    print("Native Godot integration checks passed")
