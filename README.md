# BlitzCS for Godot .NET

Run unmodified BlitzBasic / Blitz3D programs inside Godot .NET scenes (4.7.2 or later). This repository holds the Godot add-on, the host project and its tests. The compiler and runtime come from [BlitzCS](https://github.com/marcelo761/BlitzCS), included as a Git submodule.

This experimental desktop add-on runs a trusted BlitzBasic entry point in a Godot scene. It includes a sample project and a compiler. The host uses Godot's own rendering, input, 2D overlay and audio nodes. The legacy scene graph supplies transforms, collision detection and polygon picking.

## Install in an existing Godot project

Use Godot **4.7.2 .NET or later** and the **.NET 10 SDK** on Linux or Windows. The project needs a C# solution targeting `net10.0`. In the editor, use **Project → Tools → C# → Create C# Solution** if the project has no solution yet. Installing and using the add-on does not need Python.

1. Extract `BlitzCS-Addon.zip` into the directory containing `project.godot`. If the project already has a `Directory.Build.targets`, leave it in place and merge the packaged `Import` element into it when extracting. That import supplies the BlitzCS assemblies to the C# build.
2. Build using the editor's **Build** button, then enable **BlitzCS** under **Project → Project Settings → Plugins**. The plugin stays enabled as a project setting.
3. Use **Project → Tools → Import Blitz3D Project…** and select the main `.bb` file. Use **Run Blitz3D Project** in the same menu to launch the selected game. F5 continues to run your project's configured main scene.

To host BASIC inside your own scene, attach `BlitzGame.cs` to a Node3D or instance `addons/blitzcs/BlitzGame.tscn`. Set **Source** to choose a specific file. Leave it blank to follow the import selection. Disable **Quit On End** and connect **Finished** to return to your scene. Free the node before starting another BASIC session.

## Edit BASIC in the Godot editor

To run a BASIC entry point from the editor, put the program and its dependencies inside the project. Right-click the main file in the FileSystem dock and choose **Create BlitzCS Scene**. This opens a separate, editable scene that runs with **F6**. You can also set that scene as your project's main scene for **F5**. The generated BlitzGame scene uses the original program path, so changes to BASIC source are picked up on the next run. Exporting still uses the baked BlitzData program described below.

Copy a B3D model into the project with its textures next to it. Godot imports the model as a scene you can drag into another scene. The importer saves the model's initial pose as static meshes and uses the primary brush texture. Reimport the B3D after changing its textures. Use the legacy LoadAnimMesh command in BASIC for Blitz3D animation and layered materials.

With the plugin enabled, `.bb` files are a BlitzBasic script language. The FileSystem dock lists them as scripts, and the Script workspace opens, checks and saves them. Saving keeps Latin-1 text and CRLF line endings. Errors appear on their BASIC line, and the member list shows the file's functions.

The editor checks a file according to its role:
- The imported project's main file is checked as a whole Blitz3D program, with the same commands as **Import** and **Run**.
- A file that the main file includes is checked in place inside that program, including unsaved edits.
- Other files in the game's folder get a syntax check. Any other `.bb` file is a scene behaviour.

A scene behaviour drives real Godot nodes with Blitz3D entity commands. Add a **BlitzBehaviour** node as a child of a Node3D and set its **Source** to a `.bb` file. Top-level statements run once, then `OnReady()`, then `OnProcess(delta#)` every frame. `Self()` is the node named by **Target Path** (the parent by default). `PositionEntity`, `MoveEntity`, `TurnEntity`, `RotateEntity`, `ScaleEntity`, `EntityX/Y/Z` and `EntityPitch/Yaw/Roll` follow Blitz3D's left-handed axes and match the BlitzCS scene graph. `FindNode`, `NodeProperty` and `SetNodeProperty` reach other nodes and their properties. Behaviours get math, string and these node commands, not the legacy window, scene graph or audio. A runtime error names the BASIC file and line, and a loop that runs for more than 5 seconds is stopped.

Godot lets only GDExtension create script instances, so a `.bb` file cannot be a node's own script from C#. The BlitzBehaviour node is the attachment point instead.

## Open the standalone project

Import `BlitzCS-Godot.zip` in the Godot .NET Project Manager, or unzip it and open its `project.godot`. Build in the editor and press F5 for the included Orbit demo. The plugin is already enabled. After importing BASIC, F5 runs the selected game. Remove `blitzcs.cfg` to restore the demo.

Use trusted source only. BASIC can contain arbitrary C# and access files. The importer works with the original source and assets in place. Use a separate copy if a game can overwrite valuable options or saves.

## Export for Windows or Linux

Install matching Godot .NET export templates. The standalone project includes **Windows Desktop** and **Linux** x64 presets. Export the host project from **Project → Export**. To export an existing project, include a `BlitzGame` node in a scene that your exported game loads.

Use **Project → Tools → Bake Blitz3D Project for Export…** and select a `BlitzData` folder beside the exported executable. This creates `BlitzData/game.blitz` for the selected BASIC program. Copy the game's assets into that same folder, preserving relative paths. The exporter reads the compiled program from this location. Bake again after changing the project assembly, host bindings or BASIC.

Godot handles standard audio. Programs using explicit `FSOUND_*` calls need SDL3 and libsndfile for their platform. On Windows x64, make the matching `SDL3.dll` and `sndfile.dll` available to the managed native loader (for exported Windows builds with `dotnet/embed_build_outputs=false`, place them in `data_<Assembly>_windows_x86_64/` beside `Blitz3DCS.Audio.dll`). On Linux, install the matching system libraries `libSDL3.so.0` and `libsndfile.so.1`. Programs that use movie commands also need `ffmpeg` and `ffprobe` on PATH. See the [native audio setup](https://github.com/marcelo761/blitzcs/blob/main/docs/install-sdl3.md).

## Build and test from source

Building the ZIPs and running the tests need **Python 3.9 or later** in addition to Godot .NET and the .NET 10 SDK. Run it as `python` on Windows and as `python3` on most Linux distributions. The add-on, the standalone project and exported games never run Python.

Clone this repository recursively, or run `git submodule update --init` in an existing checkout. Open `godot/project.godot` directly in the editor to develop the host. Use `python scripts/build.py` to create both ZIPs in `artifacts/`. Set `GODOT_BIN` to the Godot .NET executable or put it on PATH, then use `python scripts/test.py` to verify both packages, including installing the addon into a separate project. `python scripts/test_native.py` checks the script language and behaviours through the editor's Script workspace and headless play path. Both test scripts isolate Godot user settings automatically (`APPDATA`/`LOCALAPPDATA` on Windows and `XDG_*` on Linux). Set `BLITZ_TEST_EXPORT=1` to include the export smoke test for the current OS (staging templates from `BLITZ_EXPORT_TEMPLATES`, `~/.cache/blitzcs/godot-templates`, or the user's Godot templates directory). Set `BLITZ_TEST_GPU=1` to run the Vulkan GPU suite (`frame_stability`, `animated_gpu`, `gpu_copy`, `vsync`; directly on Windows, or under headless Gamescope on Linux; `verify_frame_stability.py` falls back to a stdlib PNG reader when Pillow is absent). The [headless CI workflow](.github/workflows/ci.yml) downloads checksum-verified Godot 4.7.2 .NET and runs both suites on Linux and Windows.

## Run from the command line

After building the standalone project, replace `godot` with your Godot .NET executable's path if needed.

```text
godot --path "path/to/project" -- --blitz-main="path/to/game/Main.bb"
godot --headless --path "path/to/project" -- --blitz-import="path/to/game/Main.bb"
godot --headless --path "path/to/project" -- --blitz-main="path/to/game/Main.bb" --blitz-bake="path/to/BlitzData"
```

Use absolute paths for BASIC and output directories. To run a previously baked program in the editor build, pass `--blitz-program` with the absolute `game.blitz` path. For automated runs, `--blitz-limit=60` stops after 60 calls to `Flip`. Frame diagnostics support `--blitz-trace`, `--blitz-capture`, `--blitz-telemetry` and `--blitz-dump-frames`.

## Command coverage

The Godot registry binds **485 of 534** historical runtime names. **484** match all parameter types, optional defaults and return types. `ExecFile` also returns a status. The 564 total host commands include extensions. Language statements handled by the compiler sit outside these counts.

`python scripts/test.py` checks the packaged host and writes `artifacts/parity.json`. To inspect the live registry separately, choose a new output file and run the following commands from the repository root.

```bash
godot --headless --path godot -- --blitz-catalog="/absolute/path/catalog.json"
python external/BlitzCS/scripts/command-parity.py "/absolute/path/catalog.json"
```

The report checks declarations. Terrain detail uses a uniform triangle budget. MD2 animation recomputes normals and does not load embedded skins. The standard movie commands decode video without audio. Godot uses its own joypad mapping. The right stick drives rotation and the triggers supply U and V. The joystick backend cannot enable DirectInput.

Animated B3D models retain their original BASIC surface indices. The host uploads only referenced vertices and reuses the GPU surface when the layout permits it. `--blitz-profile` reports the number of in-place uploads per flip as `animUploads`. Scene synchronization visits enabled subtrees, hides nodes that leave the visible set and resynchronizes deferred geometry when it reappears.

For memory diagnostics, run with `--blitz-memdiag`. Every 200 flips the host forces a collection and reports managed memory, resident memory, registered buffers and live images. Disable this option when measuring frame times. Embedded model textures enter the public buffer table only when BASIC acquires a texture handle. Call `FreeTexture` once per acquired handle. Images survive `ClearWorld` and require `FreeImage` when the last user is done.

## Project maturity

These rough engineering estimates reflect the features implemented, tests run and known limitations as of December 15, 2026. They do not measure API coverage or test pass rates. See [Command coverage](#command-coverage) and [Compatibility limits](#compatibility-limits) for the evidence and known gaps.

| Component | Estimated maturity |
| --- | ---: |
| Legacy program hosting (import, run, bake) | 🟢 85% |
| Blitz3D commands and rendering in Godot | 🟠 75% |
| Editor plugin and packages | 🟠 75% |
| Performance and memory | 🟠 65% |
| BlitzBasic in the Script workspace | 🟡 55% |
| Windows support | 🟠 75% |
| Distribution and automation | 🟡 55% |
| Scene behaviours on Godot nodes | 🟡 45% |

- **Hosting:** unmodified SCP: Containment Breach imports, runs and returns to its menu on Linux and Windows. `scripts/test.py` covers import, run, bake and a compiled program; its optional export check has passed on Linux and Windows (under Smart App Control).
- **Commands and rendering:** 484 of 534 historical names match their full signature. Terrain detail, MD2 skins, movie audio and the `multiplay` commands remain gaps.
- **Performance and memory on Windows 11, Vulkan.** Godot 4.7.2 .NET ran SCP: Containment Breach 1.3.11 at 1280×720 with VSync off on a Core i5-10400F and Radeon RX 6600. Median FPS rose from 224.8 to **280.0**. The p99 frame time changed from 9.48 to **5.41 ms**. Median working set went from 1,944 to **1,586 MiB** across three 30-second runs. The timed export retained the baseline NativeInterop library. See [Windows measurements](https://github.com/marcelo761/BlitzCS.Godot/blob/main/docs/windows-performance.md) for the build details, route, ranges, private bytes and ten-minute session with three returns to the menu.
- **Earlier Linux result.** On Linux (Radeon RX 6600, vsync off), one automated 30-second SCP: Containment Breach run measured a median of 137.7 FPS and 2.3 to 2.5 GiB RSS after returning to the menu. Images that the game never frees still accumulate across sessions.
- **Script workspace:** `.bb` files open, validate and save with their BASIC line numbers. There is no code completion, symbol lookup, debugger or formatter. Checking SCP: Containment Breach as a whole program takes about 0.6 seconds each time the editor checks a file.
- **Behaviours:** a behaviour has math, string and 17 node commands. A `.bb` file cannot be a node's own script without GDExtension.
- **Windows:** `scripts/test.py` (with `BLITZ_TEST_GPU=1` and `BLITZ_TEST_EXPORT=1`) and `scripts/test_native.py` pass on Windows 11 Pro x64 (Radeon RX 6600, Vulkan, Smart App Control enabled). SCP: Containment Breach was verified in launcher mode (90 flips) and as an exported Windows Desktop build (`SCPCB.exe` + `SDL3.dll` 3.4.18 & `sndfile.dll` 1.2.2 in `data_BlitzHost_windows_x86_64/`) through main menu, New Game, level generation, 3D gameplay, pause, and clean return to menu. Editor-run `FSOUND_*` awaits updating `external/BlitzCS` to the newer `NativeAudioImportResolver` fallback, `ffmpeg`/`ffprobe` movie decoding and physical controllers remain untested on Windows, and speaker output used SDL's `dummy` audio driver in automated tests.
- **Distribution:** [v0.2.0](https://github.com/marcelo761/BlitzCS.Godot/releases/tag/v0.2.0) includes `BlitzCS-Addon.zip` and `BlitzCS-Godot.zip`. The [CI workflow](.github/workflows/ci.yml) tests both packages and the native editor integration on Windows and Ubuntu.

## Compatibility limits

- One active BASIC session per process. Godot owns the event loop. A worker preserves the original call stack, dispatches Godot operations on the main thread and waits across each `Flip`. Sync follows Godot's frame pacing. The compiler checks cancellation at BASIC loop boundaries. Blocking embedded C# cannot be interrupted safely.
- Presentation uses double-buffered offscreen `SubViewport`s swapped only at `Flip`, keeping the displayed frame frozen across mid-frame `CopyRect` readbacks and `Delay` yields. Perspective 3D cameras, lights, fog, dynamic meshes/surfaces (with automatic surface bucketing and spillover beyond Godot's 256-surface `ArrayMesh` limit), brushes, multi-layer textures (UV/UV2, Multiply/Add/Alpha/Multiply2), sprites, B3D and supported X models, basic animation sequences, orthographic overlay passes (Mix, alpha-weighted Multiply, Additive), offscreen `ImageBuffer`/`TextureBuffer` drawing, fonts, and magic-byte image decoding (including nonstandard extensions such as `.dc` and mipmapped DDS) are supported.
- `CopyRect` from the back buffer into a `TextureBuffer` stays on the GPU: the host renders the requested region, including 2D already drawn that frame, into a texture-backed viewport. Pixels are read back to the CPU only when the program locks or reads that buffer. A camera copied into a texture that it can also see (for example a security monitor) is rendered into its own viewport first, so the texture is never sampled while it is being drawn. Static copies can share geometry and keep per-copy materials. Animated copies compute poses on the CPU and update independent GPU geometry.
- `Flip 0` turns the window's vsync off (falling back to mailbox presentation when the driver has no immediate mode) and `Flip` or `Flip 1` turns it on. The mode changes only after a program asks for the other one for several consecutive flips, and the original mode is restored when the session ends. `--blitz-profile` prints frame rate, vsync mode, worker wait time, memory and the slowest host commands every 10 flips.
- File paths default to the selected game's directory. Asset lookup recognizes legacy separators and unambiguous case differences. Imported folders stay external to the project. The display mode list contains standard desktop sizes up to the current screen size.
- Standard sounds use Godot audio players; explicit `FSOUND_*` calls use the `Blitz3DCS.Audio` mixer (SDL3 + libsndfile). Cross-platform shims cover common legacy Win32 window/focus/rect/memory calls (`api_GetDesktopWindow`, `api_GetFocus`, `api_GetClientRect`, `api_SetWindowLong`, `api_SetWindowPos`, `api_GetModuleFileName`, `GlobalMemoryStatus`, `SystemProperty`), ZIP archive calls (`ZlibWapi_*`), and `BlitzMovie_*` video playback (via `ffmpeg`/`ffprobe` when installed). Arbitrary external Windows DLLs remain unsupported and fail explicitly at compile time.
- Unmodified SCP: Containment Breach (`Main.bb` + 23 includes, 564 host commands) imports directly via **Project → Tools → Import Blitz3D Project…** and has been verified on Linux x64 and Windows x64 Godot Vulkan (Radeon RX 6600) through launcher, main menu, level generation, 3D gameplay, pause, and return to main menu. This is a validated real-world compatibility test, not a claim of full playthrough or bug-free parity for every game event or shader effect.
- Tested on Linux x64 (including automated GPU frame-stability, blend, texture-copy and vsync checks under headless `gamescope` via `python scripts/test.py`) and on Windows 11 Pro x64 (Smart App Control enabled, Radeon RX 6600) across `scripts/test.py` with `BLITZ_TEST_GPU=1 BLITZ_TEST_EXPORT=1`, `scripts/test_native.py` with Godot 4.7.2, and exported SCP: Containment Breach (`ffmpeg` movie decoding and physical controllers remain untested on Windows). Mobile and web have not been validated.

## License

Apache License 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). No game source or assets are included; use your own copy of a game.
