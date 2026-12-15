#!/usr/bin/env python3
"""Verify internal Godot FramePostDraw telemetry and root-viewport dumps for frame_stability.bb."""
import csv
import glob
import os
import struct
import sys
import zlib

try:
    from PIL import Image
except ModuleNotFoundError:
    Image = None


def _paeth(a, b, c):
    p = a + b - c
    pa = abs(p - a)
    pb = abs(p - b)
    pc = abs(p - c)
    if pa <= pb and pa <= pc:
        return a
    return b if pb <= pc else c


class _PngRgbImage:
    """Minimal stdlib PNG reader (8-bit RGB/RGBA, non-interlaced) for headless environments without Pillow."""

    def __init__(self, path):
        with open(path, "rb") as handle:
            data = handle.read()
        if data[:8] != b"\x89PNG\r\n\x1a\n":
            raise ValueError(f"Not a PNG file: {path}")
        pos = 8
        idat = []
        width = height = bit_depth = color_type = interlace = 0
        while pos < len(data):
            length, kind = struct.unpack(">I4s", data[pos:pos + 8])
            chunk = data[pos + 8:pos + 8 + length]
            pos += 12 + length
            if kind == b"IHDR":
                width, height, bit_depth, color_type, _, _, interlace = struct.unpack(">IIBBBBB", chunk)
            elif kind == b"IDAT":
                idat.append(chunk)
            elif kind == b"IEND":
                break
        if bit_depth != 8 or color_type not in (2, 6) or interlace != 0:
            raise ValueError(
                f"Unsupported PNG format in {path}: depth={bit_depth}, type={color_type}, interlace={interlace}"
            )
        channels = 3 if color_type == 2 else 4
        stride = width * channels
        raw = zlib.decompress(b"".join(idat))
        rows = []
        prev = bytearray(stride)
        offset = 0
        for _ in range(height):
            flt = raw[offset]
            offset += 1
            row = bytearray(raw[offset:offset + stride])
            offset += stride
            if flt == 1:
                for i in range(channels, stride):
                    row[i] = (row[i] + row[i - channels]) & 0xFF
            elif flt == 2:
                for i in range(stride):
                    row[i] = (row[i] + prev[i]) & 0xFF
            elif flt == 3:
                for i in range(stride):
                    left = row[i - channels] if i >= channels else 0
                    row[i] = (row[i] + ((left + prev[i]) >> 1)) & 0xFF
            elif flt == 4:
                for i in range(stride):
                    left = row[i - channels] if i >= channels else 0
                    up_left = prev[i - channels] if i >= channels else 0
                    row[i] = (row[i] + _paeth(left, prev[i], up_left)) & 0xFF
            elif flt != 0:
                raise ValueError(f"Unsupported PNG filter {flt} in {path}")
            rows.append(row)
            prev = row
        self._channels = channels
        self._rows = rows

    def getpixel(self, pt):
        x, y = pt
        idx = x * self._channels
        row = self._rows[y]
        return (row[idx], row[idx + 1], row[idx + 2])


def open_rgb(path):
    if Image is not None:
        return Image.open(path).convert("RGB")
    return _PngRgbImage(path)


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
        im = open_rgb(by_flip[flip_num][0])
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
            im = open_rgb(p)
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

    for number, expected in enumerate([(26, 65, 117), (117, 65, 26), (60, 120, 180), (180, 120, 60)], 16):
        if number in (16, 18):
            assert close_rgb(sample_flip(number, (10, 10)), (0, 0, 0)), "Menu gamma leaked stale pixels"
        frame = open_rgb(by_flip[number][0])
        for xy in ((100, 150), (250, 100)):
            assert close_rgb(frame.getpixel(xy), (255, 255, 255)), (number, xy, frame.getpixel(xy))
        for xy in ((99, 150), (101, 150), (250, 99), (250, 101)):
            assert close_rgb(frame.getpixel(xy), expected), (number, xy, frame.getpixel(xy))
        actual = frame.getpixel((320, 240))
        assert close_rgb(actual, expected), f"Gamma flip {number}: got {actual}, expected {expected}"

    def text_bounds(number, top):
        frame = open_rgb(by_flip[number][0])
        columns = [x for x in range(640)
                   if any(frame.getpixel((x, y))[0] > 85 for y in range(top, top + 30))]
        assert columns, f"Missing text on flip {number}"
        return columns[0], columns[-1]

    for top in (55, 125):
        direct = text_bounds(20, top)
        for number in (21, 22):
            actual = text_bounds(number, top)
            assert max(abs(a-b) for a, b in zip(direct, actual)) <= 2, (number, direct, actual)

    print(
        f"Frame stability verification passed "
        f"({len(rows)} FramePostDraw ticks, {same_flip}/{same_flip} within-Flip identical, "
        f"{part_b_ticks} CopyRect+Delay HUD-intact ticks, all blend/transition checks exact)"
    )


if __name__ == "__main__":
    main()
