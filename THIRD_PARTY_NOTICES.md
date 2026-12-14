# Third-party notices

## Packaged with the add-on

`scripts/build.sh` copies these managed libraries into `addons/blitzcs/lib`:

| Component | License / attribution |
| --- | --- |
| BlitzCS compiler and runtime libraries (`BlitzCS.*`, `Blitz3DCS.*`) | Apache-2.0; see the [BlitzCS](https://github.com/marcelo761/BlitzCS) repository and its `NOTICE` and `THIRD_PARTY_NOTICES.md` |
| Microsoft.CodeAnalysis and Microsoft.CodeAnalysis.CSharp (Roslyn) | MIT; Microsoft Corporation ([license copy](licenses/roslyn-MIT.txt)). Roslyn's packaged [ThirdPartyNotices.rtf](licenses/roslyn-ThirdPartyNotices.rtf) is retained unmodified |

## Used but not distributed

- **Godot Engine and Godot.NET.Sdk** 4.7.2: MIT; Juan Linietsky, Ariel Manzur and Godot Engine contributors. Exports made with Godot include its own license notices.
- **.NET** 10: MIT for the core .NET projects; Microsoft, .NET Foundation and contributors.
- **SDL3, libsndfile and FFmpeg** are loaded from the system at run time when present and are not distributed here. Their notices are listed in the BlitzCS repository.

Games you run with the add-on keep their own licenses. This repository contains no game source code or assets.
