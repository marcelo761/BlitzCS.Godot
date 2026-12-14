#!/usr/bin/env python3
"""Verify internal Godot FramePostDraw telemetry and root-viewport dumps for frame_stability.bb."""
import csv
import glob
import os
import sys
from PIL import Image


def close_rgb(actual, expected, tol=3):
    return all(abs(a - e) <= tol for a, e in zip(actual, expected))


def main():
    if len(sys.argv) != 3:
        print(f"Usage: {sys.argv[0]} <telemetry.csv> <dumps_dir>", file=sys.stderr)
        sys.exit(2)
    telem_csv, dumps_dir = sys.argv[1], sys.argv[2]

    rows = []
    with open(telem_csv, "r", newline="") as f:
        for r in csv.DictReader(f):
            rows.append({
                "tick": int(r["tick"]),
                "flip": int(r["flip"]),
                "has3d": int(r["has3d"]),
                "force_draws": int(r["force_draws"]),
                "hash64": r["hash64"],
                "mean_luma": float(r["mean_luma"]),
                "midgray_pct": float(r["midgray_pct"]),
            })

    assert len(rows) >= 20, f"Expected >=20 FramePostDraw ticks, got {len(rows)}"

    # 1. Within-Flip hash stability: every consecutive pair with the same Flip MUST be bit-identical
    same_flip = 0
    mismatches = 0
    for a, b in zip(rows, rows[1:]):
        if a["flip"] == b["flip"]:
            same_flip += 1
            if a["hash64"] != b["hash64"]:
                mismatches += 1
    assert same_flip >= 10, f"Expected >=10 no-Flip yield ticks during CopyRect+Delay, got {same_flip}"
    assert mismatches == 0, f"Within-Flip presentation leak: {mismatches}/{same_flip} hash mismatches"

    # Map flip -> list of dumped PNG paths
    by_flip = {}
    for p in sorted(glob.glob(os.path.join(dumps_dir, "*.png"))):
        name = os.path.basename(p)
        # Format: <prefix>_tNNNNN_fNNNNN.png
        flip_num = int(name.rsplit("_f", 1)[1].split(".", 1)[0])
        by_flip.setdefault(flip_num, []).append(p)

    def sample_flip(flip_num, pt):
        assert flip_num in by_flip, f"Missing internal FramePostDraw dump for flip {flip_num}"
        im = Image.open(by_flip[flip_num][0]).convert("RGB")
        return im.getpixel(pt)

    # Part A: Blend accuracy over 3D
    expected_blends = {
        1: ((60, 120, 200), (180, 160, 140)),   # baseline 3D
        2: ((60, 120, 200), (180, 160, 140)),   # mul white a=1.0 (neutral)
        3: ((60, 120, 200), (180, 160, 140)),   # mul white a=0.5 (neutral)
        4: ((30, 60, 100), (90, 80, 70)),       # mul 50% gray a=1.0
        5: ((30, 60, 100), (90, 80, 70)),       # mul black a=0.5
        6: ((60, 120, 200), (180, 160, 140)),   # add black a=1.0 (neutral)
        7: ((110, 120, 200), (230, 160, 140)),  # add red(100,0,0) a=0.5
    }
    for flip_num, (exp_bg, exp_cube) in expected_blends.items():
        bg = sample_flip(flip_num, (10, 10))
        cb = sample_flip(flip_num, (320, 240))
        assert close_rgb(bg, exp_bg), f"Flip {flip_num} bg mismatch: got {bg}, expected {exp_bg}"
        assert close_rgb(cb, exp_cube), f"Flip {flip_num} cube mismatch: got {cb}, expected {exp_cube}"

    # Part B: Every single dumped tick during CopyRect + Delay (flips 8..12) MUST have green HUD + 3D
    part_b_ticks = 0
    for flip_num in range(8, 13):
        assert flip_num in by_flip, f"Missing Part B dumps for flip {flip_num}"
        for p in by_flip[flip_num]:
            im = Image.open(p).convert("RGB")
            hud = im.getpixel((320, 40))
            bg = im.getpixel((10, 240))
            assert close_rgb(hud, (0, 240, 0)), f"Partial frame / missing HUD in {p}: hud={hud}"
            assert close_rgb(bg, (40, 80, 160)), f"Corrupt 3D bg in {p}: bg={bg}"
            part_b_ticks += 1
    assert part_b_ticks >= 10, f"Expected >=10 consecutive Part B ticks, got {part_b_ticks}"

    # Part C: 3D -> 2D Menu (no Cls & Cls) -> 3D re-entry
    assert close_rgb(sample_flip(13, (10, 10)), (0, 0, 0)), "Flip 13 (2D no Cls) leaked non-black bg"
    assert close_rgb(sample_flip(13, (320, 240)), (0, 0, 0)), "Flip 13 (2D no Cls) leaked stale 3D cube"
    assert close_rgb(sample_flip(14, (10, 10)), (0, 0, 0)), "Flip 14 (2D Cls) bg mismatch"
    assert close_rgb(sample_flip(14, (150, 150)), (20, 60, 200)), "Flip 14 blue rect mismatch"
    assert close_rgb(sample_flip(15, (10, 10)), (30, 180, 60)), "Flip 15 3D re-entry bg mismatch"
    assert close_rgb(sample_flip(15, (320, 240)), (255, 255, 0)), "Flip 15 3D re-entry cube mismatch"

    print(
        f"Frame stability verification passed "
        f"({len(rows)} FramePostDraw ticks, {same_flip}/{same_flip} within-Flip identical, "
        f"{part_b_ticks} CopyRect+Delay HUD-intact ticks, all blend/transition checks exact)"
    )


if __name__ == "__main__":
    main()
