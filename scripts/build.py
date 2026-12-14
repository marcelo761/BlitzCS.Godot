"""Build the portable project and installable addon ZIPs with .NET 10."""
from pathlib import Path
from subprocess import run
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "godot"
ADDON = PROJECT / "addons" / "blitzcs"
OUTPUT = ROOT / "artifacts"

ASSEMBLIES = (
    "Blitz3DCS.Audio", "Blitz3DCS.Engine", "Blitz3DCS.Runtime",
    "BlitzCS.LegacyRuntime", "BlitzCS.Compiler", "BlitzCS.NativeInterop",
    "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp",
)


def package(filename, files, prefix=""):
    output = OUTPUT / filename
    temporary = output.with_suffix(".tmp")
    with ZipFile(temporary, "w", ZIP_DEFLATED) as archive:
        for name, source in sorted(files.items()):
            archive.write(source, prefix + name)
        archive.writestr(prefix + "addons/blitzcs/lib/.gdignore", "")
    temporary.replace(output)
    print(output)


def main():
    if not (ROOT / "external/BlitzCS/src/BlitzCS.Compiler/BlitzCS.Compiler.csproj").is_file():
        raise SystemExit("Initialize the dependency with git submodule update --init.")
    run(["dotnet", "build", PROJECT / "BlitzHost.csproj", "--nologo"], check=True)
    OUTPUT.mkdir(exist_ok=True)
    binaries = PROJECT / ".godot/mono/temp/bin/Debug"
    docs = [ROOT / name for name in ("LICENSE", "NOTICE", "THIRD_PARTY_NOTICES.md", "README.md")]
    docs.extend((ROOT / "licenses").glob("roslyn-*"))
    addon = {f"addons/blitzcs/{path.name}": path for path in ADDON.iterdir()
             if path.suffix in {".cs", ".props", ".tscn", ".cfg"}}
    addon.update({f"addons/blitzcs/lib/{name}.dll": binaries / f"{name}.dll" for name in ASSEMBLIES})
    addon.update({f"addons/blitzcs/{path.relative_to(ROOT).as_posix()}": path for path in docs})
    addon["Directory.Build.targets"] = PROJECT / "Directory.Build.targets"
    package("BlitzCS-Addon.zip", addon)
    project = addon | {path.relative_to(ROOT).as_posix(): path for path in docs}
    for name in (".gitignore", "project.godot", "BlitzHost.csproj", "BlitzHost.sln", "export_presets.cfg"):
        project[name] = PROJECT / name
    project.update({f"demo/{path.name}": path for path in (PROJECT / "demo").glob("*.bb")})
    package("BlitzCS-Godot.zip", project, "BlitzCS-Godot/")


if __name__ == "__main__":
    main()
