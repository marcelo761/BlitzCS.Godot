# BlitzCS for Godot .NET

Run unmodified BlitzBasic / Blitz3D programs inside Godot 4.7 .NET scenes. This repository holds the Godot add-on, the host project and its tests. The compiler and runtime come from [BlitzCS](https://github.com/marcelo761/BlitzCS), included as a Git submodule.

This experimental desktop add-on runs a trusted BlitzBasic entry point in a Godot scene. It includes a sample project and a compiler. The host uses Godot's own rendering, input, 2D overlay and audio nodes. The legacy scene graph supplies transforms, collision detection and polygon picking.

## Building from source

```bash
git clone --recursive https://github.com/marcelo761/BlitzCS.Godot.git
cd BlitzCS.Godot
./godot/launch.sh
```

If you cloned without `--recursive`, run `git submodule update --init` first. `bash scripts/build.sh` packages a relocatable project in `artifacts/BlitzCS-Godot.zip`. `bash scripts/test.sh` checks a fresh extraction of that package. With `gamescope` and Pillow installed, it also runs GPU checks (frame stability, blending, texture copies and vsync) on an isolated headless display. Set `BLITZ_TEST_GPU=1` to require them and `BLITZ_TEST_EXPORT=1` to include a Linux export (needs the Godot 4.7.2 .NET export templates).

## Quick start

Install Godot 4.7.2 **.NET** and the .NET 10 SDK. Unzip the project into a writable folder.

- On Linux run `./launch.sh` in the project directory. If necessary set `GODOT_BIN` to the absolute path of the Godot .NET executable. The launcher builds before opening the editor.
- Alternatively run `dotnet build BlitzHost.csproj` and open `project.godot` in the .NET editor using .NET 10. The initial build may need NuGet access.
- Press F5 for the included Orbit demo. Space pauses the animation and Escape exits.
- Choose **Project → Tools → Import Blitz3D Project…** and select the game's main `.bb` file. The plugin validates the source and includes before saving the selection to `blitzcs.cfg`. Press F5 to run it. Remove this local settings file to restore the demo.

Use trusted source only. BASIC can contain arbitrary C# and read or modify files. The importer references the existing game directory in place. Use a separate copy if the game can overwrite valuable options or saves. It does not convert the code to GDScript or generate editable scenes for each level.

## Running without the editor

From this project's directory after building, pass an absolute source path. Quoted arguments work with spaces.

```bash
./launch.sh --no-build -- --blitz-main="/path/to/game/Main.bb"
./launch.sh --no-build --headless -- --blitz-import="/path/to/game/Main.bb"
./launch.sh --no-build --headless -- --blitz-limit=60
```

The first command runs once. The second validates and remembers the source. The third runs the current selection for at most 60 calls to `Flip`. This limit does not stop code that never flips. With a real display, `--blitz-capture=/absolute/path.png` saves the viewport at normal completion or the flip limit. For rendering verification, `--blitz-trace` logs per-flip and `RenderingServer.FramePostDraw` metadata, `--blitz-telemetry=/path/out.csv` records per-presentation-frame root-viewport luminance/hash telemetry in memory and writes it on exit, and `--blitz-dump-frames=/path/prefix:startTick:endTick` saves bounded internal root-viewport PNG sequences asynchronously.

## Existing Godot projects

Use a .NET 10 project with a compatible Godot SDK. Copy the packaged `addons/blitzcs` folder including `lib`, and add `<Import Project="addons/blitzcs/BlitzCS.props" />` inside your project file. Enable implicit usings and C# 14. Build, then enable **BlitzCS** under Project Settings → Plugins. Attach `BlitzGame.cs` to a Node3D in the main scene. Set its Source to a .bb path or use the import menu. Leave Source blank to follow the saved selection. Disable Quit On End and connect the Finished signal to return to your own scene. Free the node before starting another session.

## Linux x64 export

Install the matching Godot 4.7.2 .NET export templates. Run this from the host project to export the demo or your current selection. Use a new directory outside the Godot project.

```bash
./export-linux.sh ../my-build
../my-build/Game.x86_64
```

You can pass an absolute path to a different main `.bb` as the second argument. Copy the assets that game needs to `../my-build/BlitzData/` before launch, keeping their original relative paths. Keep the entire export directory together. The script leaves your game directory untouched. It packages the compiled program and skips automatic asset copying to avoid including unrelated files, saves and source.

## Precompiled desktop programs

```bash
./launch.sh --no-build --headless -- --blitz-main="/path/to/game/Main.bb" --blitz-bake="/path/to/new/BlitzData"
./launch.sh --no-build -- --blitz-program="/path/to/new/BlitzData/game.blitz"
```

The first command emits a managed program and refuses to overwrite an existing file. Put the game's data files inside this BlitzData directory with their original relative paths. For a desktop Godot .NET export, place BlitzData beside the executable. The exported host looks for `BlitzData/game.blitz` and uses its containing directory for filesystem access. Rebuild this program after changing the project assembly name, bindings or BASIC. From a repository checkout, use `BLITZ_TEST_EXPORT=1 bash scripts/test.sh` to include the Linux export in the integration tests.

## Command coverage

The Godot registry binds **485 of 534** historical runtime names. **484** match all parameter types, optional defaults and return types. `ExecFile` also returns a status. The 564 total host commands include extensions. Language statements handled by the compiler sit outside these counts.

`bash scripts/test.sh` checks the packaged host and writes `artifacts/parity.json`. To inspect the live registry separately, choose a new output file and run the following commands from the repository root.

```bash
./godot/launch.sh --headless -- --blitz-catalog="$PWD/catalog.json"
python3 external/BlitzCS/scripts/command-parity.py catalog.json
```

The report checks declarations. Terrain detail uses a uniform triangle budget. MD2 animation recomputes normals and does not load embedded skins. The standard movie commands decode video without audio. Godot uses its own joypad mapping. The right stick drives rotation and the triggers supply U and V. The joystick backend cannot enable DirectInput.

Animated B3D models retain their original BASIC surface indices. The host uploads only referenced vertices and reuses the GPU surface when the layout permits it. `--blitz-profile` reports the number of in-place uploads per flip as `animUploads`. Scene synchronization visits enabled subtrees, hides nodes that leave the visible set and resynchronizes deferred geometry when it reappears.

For memory diagnostics, run with `--blitz-memdiag`. Every 200 flips the host forces a collection and reports managed memory, resident memory, registered buffers and live images. Disable this option when measuring frame times. Embedded model textures enter the public buffer table only when BASIC acquires a texture handle. Call `FreeTexture` once per acquired handle. Images survive `ClearWorld` and require `FreeImage` when the last user is done.

## Compatibility limits

- One active BASIC session per process. Godot owns the event loop. A worker preserves the original call stack, dispatches Godot operations on the main thread and waits across each `Flip`. Sync follows Godot's frame pacing. The compiler checks cancellation at BASIC loop boundaries. Blocking embedded C# cannot be interrupted safely.
- Presentation uses double-buffered offscreen `SubViewport`s swapped only at `Flip`, keeping the displayed frame frozen across mid-frame `CopyRect` readbacks and `Delay` yields. Perspective 3D cameras, lights, fog, dynamic meshes/surfaces (with automatic surface bucketing and spillover beyond Godot's 256-surface `ArrayMesh` limit), brushes, multi-layer textures (UV/UV2, Multiply/Add/Alpha/Multiply2), sprites, B3D and supported X models, basic animation sequences, orthographic overlay passes (Mix, alpha-weighted Multiply, Additive), offscreen `ImageBuffer`/`TextureBuffer` drawing, fonts, and magic-byte image decoding (including nonstandard extensions such as `.dc` and mipmapped DDS) are supported.
- `CopyRect` from the back buffer into a `TextureBuffer` stays on the GPU: the host renders the requested region, including 2D already drawn that frame, into a texture-backed viewport. Pixels are read back to the CPU only when the program locks or reads that buffer. A camera copied into a texture that it can also see (for example a security monitor) is rendered into its own viewport first, so the texture is never sampled while it is being drawn. Static copies can share geometry and keep per-copy materials. Animated copies compute poses on the CPU and update independent GPU geometry.
- `Flip 0` turns the window's vsync off (falling back to mailbox presentation when the driver has no immediate mode) and `Flip` or `Flip 1` turns it on. The mode changes only after a program asks for the other one for several consecutive flips, and the original mode is restored when the session ends. `--blitz-profile` prints frame rate, vsync mode, worker wait time, memory and the slowest host commands every 10 flips.
- File paths default to the selected game's directory. Asset lookup recognizes legacy separators and unambiguous case differences. Imported folders stay external to the project. The display mode list contains standard desktop sizes up to the current screen size.
- Standard sounds use Godot audio players; explicit `FSOUND_*` calls use the `Blitz3DCS.Audio` mixer (SDL3 + libsndfile). Cross-platform shims cover common legacy Win32 window/focus/rect/memory calls (`api_GetDesktopWindow`, `api_GetFocus`, `api_GetClientRect`, `api_SetWindowLong`, `api_SetWindowPos`, `api_GetModuleFileName`, `GlobalMemoryStatus`, `SystemProperty`), ZIP archive calls (`ZlibWapi_*`), and `BlitzMovie_*` video playback (via `ffmpeg`/`ffprobe` when installed). Arbitrary external Windows DLLs remain unsupported and fail explicitly at compile time.
- Unmodified SCP: Containment Breach (`Main.bb` + 23 includes, 564 host commands) imports directly via **Project → Tools → Import Blitz3D Project…** and has been verified on Linux x64 Godot Vulkan through launcher, main menu, level generation, 3D gameplay (both intro enabled and intro disabled), movement/mouselook, pause/resume, and return to main menu. This is a validated real-world compatibility test, not a claim of full playthrough or bug-free parity for every game event or shader effect.
- Tested on Linux x64 (including automated GPU frame-stability, blend, texture-copy and vsync checks under headless `gamescope` via `bash scripts/test.sh`). Native Windows, mobile and web have not been validated.

## License

Apache License 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). No game source or assets are included; use your own copy of a game.
