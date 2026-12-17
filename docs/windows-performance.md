# SCP: Containment Breach with BlitzCS.Godot on Windows

Median FPS rose by 24.6% and p99 frame time fell by 43.0% in the short test. The single slowest short frame rose from 14.143 to 15.276 ms. Over ten minutes, the p99-to-median ratio fell from 2.767 to 1.764. The highest segment median for working set during the ten-minute session was 1,859.1 MiB. Peak private bytes reached 3,641.2 MiB. At least one memory counter increased between consecutive returns to the menu. No measured gameplay frame exceeded 33 ms in the long run.

The baseline is [`03e806e`](https://github.com/marcelo761/BlitzCS.Godot/commit/03e806e). The updated build is [`0644894`](https://github.com/marcelo761/BlitzCS.Godot/commit/0644894). The pinned engine and compiler are [`82bbbb3`](https://github.com/marcelo761/blitzcs/commit/82bbbb3ee7beaeea812608c971ee5058b43db2c3).

## Three fresh 30-second runs

| Version | FPS | p50 ms | p95 ms | p99 ms | Max ms | p99/p50 | >33 ms | WS MiB | Private MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Original Blitz3D | 140.52 (139.25–156.74) | 7.116 | 9.258 | 11.281 | 42.397 | 1.585 | 3 | 1411.7 | 1470.3 |
| Baseline | 224.79 (223.16–225.43) | 4.449 | 8.648 | 9.483 | 14.143 | 2.133 | 0 | 1943.7 | 3201.9 |
| Updated | 280.03 (277.67–281.21) | 3.571 | 4.686 | 5.407 | 15.276 | 1.517 | 0 | 1585.9 | 2837.2 |

## Ten minutes with three returns to the menu

| Version | FPS | p50 ms | p95 ms | p99 ms | Max ms | p99/p50 | >33 ms | WS MiB | Private MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Original Blitz3D | 182.63 | 5.476 | 7.715 | 9.235 | 55.104 | 1.687 | 12 | 1434.5 | 1498.6 |
| Baseline | 317.17 | 3.153 | 7.229 | 8.722 | 17.344 | 2.767 | 0 | 2341.0 | 4132.0 |
| Updated | 355.75 | 2.811 | 4.190 | 4.957 | 15.144 | 1.764 | 0 | 1859.1 | 3639.0 |

| Version | MiB | Start | Return 1 | Return 2 | Return 3 | Δ 1→2 | Δ 2→3 |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Original Blitz3D | WS | 233.56 | 389.81 | 412.80 | 433.88 | 22.99 | 21.09 |
| Original Blitz3D | Private | 233.78 | 410.18 | 434.17 | 458.57 | 24.00 | 24.39 |
| Baseline | WS | 404.50 | 682.41 | 695.85 | 704.60 | 13.44 | 8.75 |
| Baseline | Private | 484.61 | 1919.58 | 2449.68 | 2460.27 | 530.10 | 10.59 |
| Updated | WS | 407.22 | 674.03 | 699.71 | 707.54 | 25.68 | 7.83 |
| Updated | Private | 485.46 | 1907.43 | 2448.47 | 2470.20 | 541.04 | 21.74 |

### Each 200-second segment

| Segment | FPS | p50 ms | p95 ms | p99 ms | Max ms | >33 ms | WS MiB | Private MiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Original Blitz3D 1 | 183.70 | 5.444 | 7.731 | 9.391 | 55.104 | 9 | 1411.0 | 1472.7 |
| Original Blitz3D 2 | 182.03 | 5.494 | 7.663 | 9.137 | 49.079 | 1 | 1423.4 | 1486.7 |
| Original Blitz3D 3 | 182.18 | 5.489 | 7.751 | 9.196 | 53.465 | 2 | 1434.5 | 1498.6 |
| Baseline 1 | 307.15 | 3.256 | 7.347 | 8.734 | 17.344 | 0 | 1945.0 | 3202.2 |
| Baseline 2 | 324.03 | 3.086 | 7.139 | 8.699 | 17.257 | 0 | 2341.0 | 4132.0 |
| Baseline 3 | 320.14 | 3.124 | 7.211 | 8.730 | 13.916 | 0 | 2208.1 | 3990.9 |
| Updated 1 | 354.40 | 2.822 | 4.234 | 5.021 | 13.268 | 0 | 1595.3 | 2844.4 |
| Updated 2 | 357.02 | 2.801 | 4.205 | 4.966 | 14.344 | 0 | 1805.6 | 3584.6 |
| Updated 3 | 356.01 | 2.809 | 4.121 | 4.869 | 15.144 | 0 | 1859.1 | 3639.0 |

### Frame spikes around the audio event

These are the longest frames between seconds 60 and 62 of each 200-second segment, in milliseconds. The same time window can contain unrelated work. Only the separate traces identify a call stack.

| Build | First | Second | Third | Median of maxima |
| --- | ---: | ---: | ---: | ---: |
| Original Blitz3D | 51.636 | 49.079 | 53.465 | 51.636 |
| Baseline | 8.632 | 10.116 | 9.388 | 9.388 |
| Updated | 10.691 | 9.101 | 8.440 | 9.101 |

### Peak process memory and slow frames

| Version | Peak WS MiB | Peak private MiB | Frames | >2× p50 |
| --- | ---: | ---: | ---: | ---: |
| Original Blitz3D / 30 s | 1422.5 | 1479.5 | 12858 | 28 |
| Baseline / 30 s | 1959.5 | 3213.3 | 18580 | 652 |
| Updated / 30 s | 1600.9 | 2843.3 | 24438 | 68 |
| Original Blitz3D / 600 s | 1438.7 | 1502.2 | 106481 | 176 |
| Baseline / 600 s | 2344.9 | 4136.9 | 166812 | 12927 |
| Updated / 600 s | 1861.1 | 3641.2 | 204987 | 779 |

## Measurement method

The three builds ran locally on Windows 11 Pro x64 (10.0.26300), an Intel Core i5-10400F, 24 GiB RAM and a Radeon RX 6600 with driver 32.0.21045.29003. The desktop was 1920×1080 at 59 Hz. Tests used .NET SDK 10.0.405 and windowed 1280×720 output. The original Blitz3D executable used the same assets.

SCP: Containment Breach 1.3.11 ran on Safe with seed `93uq2s`, the intro and VSync disabled and the in-game volumes at zero. SDL3 and Godot used dummy audio output. The original executable uses FMOD and has no SDL dummy backend. The same movement sequence held W, moved the camera by 60, 60, −40, −80 and 30 units at 250 ms intervals, then used S for 600 ms. Input was adapted to the mouse API of each host. A focus loss during the run invalidated the sample. Seed and difficulty were checked against images of the reference UI.

Each short test started a new process, played for 30 seconds, then returned to the menu. Each long test played three 200-second segments in a single process and returned to the menu after each segment. No loading, menu or diagnostic frames enter gameplay scores.

PresentMon 2.6.1 recorded `msBetweenPresents` for the game PID. Only complete intervals inside a gameplay window count. This measures application presents including ones the compositor drops. Runs require one swap chain, no reported event loss, consistent QPC timestamps and full coverage. FPS is 1,000 divided by the median interval in ms. The short table uses the median of three runs per metric, the FPS range, the largest maximum and the total count over 33 ms. The long test pools all gameplay frames. The p99/p50 column uses the measured ratios before rounding.

WS is process working set. Private bytes measure private committed memory. They overlap. Each gameplay segment uses its median memory sample. The long table reports the highest of the three segment medians. Menu samples exclude the first four seconds after each return. The peak table uses the single largest gameplay sample. Individual timings depend on CPU scheduling, driver state and the game events triggered on this route.

The updated host used Godot 4.7.2 .NET, a Windows Desktop release export, a baked BASIC program and the Mobile renderer on Vulkan 1.4.315. The baseline used the same settings. The captured Godot mouse used relative motion. Windows Application Control prevented the exported game from loading the newly built NativeInterop library on this PC. The timed export used the baseline 53655f5 NativeInterop assembly and its symbols. The library source tree was identical at both revisions. The other 235 files matched the updated release export, including the new host, compiler and baked game.

## Changes measured separately

Each row compares one patch with its control, using three runs per side. Short tests last 30 seconds unless a row states otherwise. Later experiments share a control and change one compiled component at a time. The ranges show run-to-run variation. The p99 and memory columns show before → after. Adding the differences between rows would overstate the result.

| Commit | Change | FPS before | FPS after | p99 ms | WS MiB | Private MiB |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| [`e0d82ed`](https://github.com/marcelo761/BlitzCS.Godot/commit/e0d82ed54a5a9a6e0145f54d13a3158d14af1cfd) | Short spin before waiting on the worker event | 224.79 (223.16–225.43) | 239.77 (237.74–245.39) | 9.483 → 9.148 | 1943.7 → 1944.1 | 3201.9 → 3202.8 |
| [`ac5ebee`](https://github.com/marcelo761/BlitzCS.Godot/commit/ac5ebee8c621c6a49373549ea6ee5da8255c02eb) | Group generated nodes in large scenes | 239.77 (237.74–245.39) | 248.84 (247.65–250.68) | 9.148 → 6.223 | 1944.1 → 1959.7 | 3202.8 → 3218.4 |
| [`b7772c2`](https://github.com/marcelo761/BlitzCS.Godot/commit/b7772c25fa7426622047a271f1f2831182a4e901) | Create editable file pixels on demand | 246.80 (245.77–252.67) | 248.21 (247.52–251.92) | 6.300 → 6.001 | 1945.3 → 1650.6 | 3200.8 → 2900.3 |
| [`31e27aa`](https://github.com/marcelo761/BlitzCS.Godot/commit/31e27aaabdaeff59b0e88ac1ad42832d176d8146) | Share pose vertices across material groups | 244.74 (231.53–249.45) | 262.49 (259.35–263.55) | 6.332 → 5.845 | 1638.2 → 1578.4 | 2891.7 → 2830.2 |
| [`1b8130f`](https://github.com/marcelo761/BlitzCS.Godot/commit/1b8130f2c49127ae326fe5f14abc45c5b5c09b8b) | Run visibility queries on the worker and reuse mesh bounds | 259.28 (259.04–260.22) | 266.21 (265.21–268.03) | 5.984 → 6.053 | 1580.5 → 1580.1 | 2828.7 → 2828.4 |
| [`366af92`](https://github.com/marcelo761/BlitzCS.Godot/commit/366af9271e580d24e8c4b5bed2220aaeb57abff8) | Reuse a callback per audio channel | 265.15 (261.27–267.28) | 269.21 (267.75–275.49) | 5.918 → 5.842 | 1585.3 → 1586.5 | 2833.5 → 2836.7 |
| [`fc4cbeb`](https://github.com/marcelo761/BlitzCS.Godot/commit/fc4cbebc4c5c57d892ea8d18a940aff2cc2c12b2) | Queue property values without closures | 265.15 (261.27–267.28) | 266.97 (260.95–267.42) | 5.918 → 6.049 | 1585.3 → 1580.9 | 2833.5 → 2827.6 |
| [`9c241eb`](https://github.com/marcelo761/BlitzCS.Godot/commit/9c241ebe2f5bcfbe712bfd05a11a67e43699f644) | Reuse clipping buffers for 2D overlays | 265.15 (261.27–267.28) | 266.62 (263.18–271.74) | 5.918 → 5.866 | 1585.3 → 1586.3 | 2833.5 → 2835.7 |

### Generated BASIC code

| Commit | Change | FPS before | FPS after | p99 ms | WS MiB | Private MiB |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| [`1c82c75`](https://github.com/marcelo761/blitzcs/commit/1c82c75f481c3f8ba2ad988545f513a3f529d1c1) | Ordinal dispatch for literal string Select | 246.79 (245.18–252.49) | 246.96 (243.50–247.09) | 6.192 → 6.204 | 1646.8 → 1642.3 | 2901.0 → 2894.8 |
| [`ef8697e`](https://github.com/marcelo761/blitzcs/commit/ef8697e24c3cb74450f861fa5190e2f578e0b92f) | Reuse repeated string field labels | 265.15 (261.27–267.28) | 267.13 (262.02–277.88) | 5.918 → 5.698 | 1585.3 → 1583.6 | 2833.5 → 2831.9 |
| [`bac6448`](https://github.com/marcelo761/blitzcs/commit/bac644889fff9180daed75104b88b18abe921c98) | Skip deleted-node bookkeeping in live For Each lists | 265.15 (261.27–267.28) | 268.98 (266.50–270.98) | 5.918 → 5.943 | 1585.3 → 1581.4 | 2833.5 → 2832.6 |

The first compiler comparison used the host with direct file textures. Subsequent compiler comparisons used the host with worker visibility queries. The final export includes the pinned engine and compiler. The [Windows runtime results](https://github.com/marcelo761/blitzcs/blob/82bbbb3ee7beaeea812608c971ee5058b43db2c3/docs/windows-performance.md) give the independent engine measurements.

## Isolated CPU measurements

Medians and ranges of seven paired repetitions on the same machine. The table times a single operation in a repeated workload. These values do not predict a frame rate.

| Operation | Before | After | Check |
| --- | ---: | ---: | ---: |
| Clip one overlay triangle, 20,000 test inputs | 1,320.31 (329.20–1,361.11) ns | 637.97 (111.69–650.08) ns | 1,631 → 0 B per triangle |
| Literal string Select, 74 names and one miss, 900,000 dispatches | 126.13 (125.60–317.01) ns | 5.51 (5.31–5.72) ns | 0 B in both runs |
| Same names, 900,000 formatted labels after warm-up | 29.54 (28.56–37.96) ns | 22.80 (22.50–22.95) ns | 53,856,000 → 0 B per batch |
| 40,000 iterations of a 256-object list, per object | 12.96 (8.01–14.08) ns | 6.72 (6.38–6.92) ns | 0 B in both runs |

The clipping comparison checked 44,707 output vertices including degenerate inputs. Position, color and UV data were bit-identical. The wide timing ranges make the allocation reduction the stronger result.

The label cache holds at most 512 entries per thread and ignores labels over 256 characters. Arguments still execute in source order. Allocation savings depend on reusing the same immutable strings.

## CPU work behind slow frames

On the initial host the built-in profiler reported 67.54 synchronous calls per flip. The BASIC worker spent 4.227 ms waiting in a 5.706 ms profiled frame. This interval overlaps main-thread work. The mean cost of `UpdateWorld` was 0.203 ms. The estimated time outside the pump grew from 1.285 to 2.404 ms between the fastest and slowest deciles of ten-flip windows. `RenderWorld` grew from 0.863 to 0.962 ms. Profiling changes the timings, so these figures describe where time went.

After bounding the spin before blocking, 223 of 225 frames above twice the median had their largest excess between returning from the pump and Godot's pre-draw signal. The scene had over 25,000 siblings. On every one of the 127 frames dominated by `FreeEntity`, that interval exceeded 3 ms. Grouping generated nodes in batches of 256 cut the count of frames above twice the median from 225 of 6,362 to 3 of 7,052 in separate diagnostic runs. Internal Godot node paths can differ in large scenes. BASIC handles and the logical parent relationship stay intact.

A 66-second trace after the texture change sampled 34,296 BASIC worker stacks, including blocked time. The worker was waiting in 66.78% of samples. `UpdateNPCs` appeared in 14.21%, `UpdateEvents` in 6.56% including room updates, and `UpdateWorld` in 4.81%. The worker allocated an estimated 465 MiB, including 259 MiB of strings and 99 MiB of delegates. These are cumulative sampled allocations. The application can free them during play.

The direct file path keeps original image dimensions and pixels. A writable CPU copy is available when BASIC first requests it. In separate memory captures, managed pixel storage fell from 490.59 to 79.70 MiB and 81.50 MiB of native images still awaited upload. Animated material groups share geometry until an edit or an independent copy requires separate vertices.

### Allocations and event stacks

Both samples cover about 66 seconds of active play and include the audio event. The earlier trace used direct file textures. The updated trace includes all accepted changes. Stack percentages include waiting. Allocation ticks estimate cumulative MiB. A zero means no matching sample. Rows with an operation in the stack can overlap, including work on other threads. String attribution uses the innermost BASIC function after skipping its string conversion helper.

| Sample | Earlier | Updated |
| --- | ---: | ---: |
| Duration in s | 66.02 | 66.03 |
| BASIC thread samples | 34296 | 33654 |
| UpdateEvents, % | 6.56 | 5.85 |
| UpdateRooms, % | 2.83 | 1.71 |
| UpdateNPCs, % | 14.21 | 11.44 |
| UpdateWorld, % | 4.81 | 2.34 |
| GatherEnabled, % | 0.34 | 0.02 |
| ProcessCollisions, % | 3.40 | 2.04 |
| BASIC thread, MiB | 465.18 | 101.67 |
| Strings, MiB | 259.24 | 10.17 |
| Action delegates, MiB | 99.02 | 50.51 |
| Strings attributed to UpdateEvents, MiB | 77.69 | 8.13 |
| Strings attributed to UpdateItems, MiB | 132.66 | 0.00 |
| ChannelPlaying in stack, MiB | 40.76 | 0.00 |
| ScaleSprite in stack, MiB | 31.01 | 0.00 |
| ClipEdge in stack, MiB | 36.80 | 0.00 |
| RenderOrthoOverlayPassMain in stack, MiB | 108.57 | 41.59 |
| RebuildCollisionCache in stack, MiB | 5.08 | 1.02 |
| ForgetCollisionState in stack, MiB | 0.30 | 0.00 |
| BB.updateevents in stack, MiB | 119.39 | 13.26 |

## Where memory goes

A separate run of each build recorded the first gameplay segment after a forced collection. These snapshots use different sampling times from the process memory measurements above. CPU pixels, mesh capacity, collision data and PCM are components of the managed heap. Used mesh bytes are part of capacity. The remainder is an estimate by subtraction. The dedicated GPU counter, render targets and texture totals can overlap. A dash means that the provider did not report that value.

| Category in MiB | Baseline | Updated |
| --- | ---: | ---: |
| Live managed heap | 1020.18 | 538.92 |
| CPU pixels and decode cache | 490.59 | 79.35 |
| Pending native images | — | 81.50 |
| CPU mesh capacity | 245.36 | 178.96 |
| CPU mesh data | 205.12 | 138.73 |
| PCM audio | 0.00 | 0.00 |
| Audio stream buffers | 0.16 | 0.16 |
| Remaining managed data | 284.08 | 280.45 |
| GC committed | 1133.94 | 698.45 |
| Heap fragmentation | 100.29 | 144.49 |
| Private bytes outside the GC | 1990.66 | 2060.30 |
| GPU textures | 968.77 | 966.14 |
| Render buffers | 151.62 | 151.62 |
| Viewport color buffers, minimum | 42.55 | 42.55 |
| Godot video memory | 1163.68 | 1161.06 |
| Dedicated process GPU memory | 1418.50 | 1418.50 |

| Count | Baseline | Updated |
| --- | ---: | ---: |
| Godot objects | 35548 | 35727 |
| Godot nodes | 25327 | 25442 |
| Draw calls | 89 | 91 |
| Meshes | 22212 | 22216 |
| Surfaces | 30785 | 30789 |
| Vertex stores | 11430 | 7977 |
| Textures with both masks | 0 | 0 |

Godot's rendering monitors include texture and buffer memory. Three 1280×720 viewports and two 2048×2048 viewports account for at least 42.55 MiB of RGBA8 color attachments before depth or other buffers. File audio in the sampled scene included six compressed Ogg streams. Windows and the renderer count different allocations. Windows dedicated memory rose in roughly 257 MiB steps at the menu in a separate diagnostic session even as Godot reported much smaller changes.

Image handles can survive a world clear. In a separate three-level Godot diagnostic, the game retained 128, 196 and 264 image handles at consecutive menus. Releasing these automatically could invalidate later BASIC calls. Private bytes also include native commitments and allocator or driver reservations. An increase in this counter alone cannot identify which objects are live.
