"""Create a three-vertex B3D fixture (and optional JPEG fixture with nonstandard extension)."""
import base64
from pathlib import Path
from struct import pack
import sys


def chunk(tag, data):
    return tag.encode("ascii") + pack("<I", len(data)) + data


vertices = chunk("VRTS", pack("<iii9f", 0, 0, 2, -1, -1, 0, 0, 1, 0, 1, -1, 0))
triangles = chunk("TRIS", pack("<4i", -1, 0, 1, 2))
mesh = chunk("MESH", pack("<i", -1) + vertices + triangles)
keys = chunk("KEYS", pack("<ii3fi3f", 1, 0, 0, 0, 0, 12, 1, 0, 0))
animation = chunk("ANIM", pack("<iif", 1, 12, 30))
header = b"Triangle\0" + pack("<10f", 0, 0, 0, 1, 1, 1, 1, 0, 0, 0)
node = chunk("NODE", header + mesh + keys + animation)
Path(sys.argv[1]).write_bytes(chunk("BB3D", pack("<i", 1) + node))

if len(sys.argv) >= 3:
    # Minimal valid 4x4 RGB JPEG used to test magic-byte decoding with nonstandard extensions (e.g. .dc).
    tiny_jpg = base64.b64decode(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQ"
        "ERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQU"
        "FBQUFBQUFBQUFBQUFBT/wAARCAAEAAQDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAA"
        "AgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6"
        "Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXG"
        "x8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREA"
        "AgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5"
        "OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPE"
        "xcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwCpRRRX4ef0gf/Z"
    )
    Path(sys.argv[2]).write_bytes(tiny_jpg)

    # A material-owned image must not be pinned in the BASIC buffer table.
    texture = chunk("TEXS", b"GFX/tiny.dc\0" + pack("<ii5f", 1, 2, 0, 0, 1, 1, 0))
    brush = chunk("BRUS", pack("<i", 1) + b"test\0" + pack("<5fiii", 1, 1, 1, 1, 0, 1, 0, 0))
    textured_mesh = chunk("MESH", pack("<i", 0) + vertices + chunk("TRIS", pack("<4i", 0, 0, 1, 2)))
    textured_node = chunk("NODE", header + textured_mesh)
    Path(sys.argv[1]).with_name("textured.b3d").write_bytes(
        chunk("BB3D", pack("<i", 1) + texture + brush + textured_node))

    # Deliberately point UV0 at red and the flagged secondary UV set at blue.
    uv2_path = Path(sys.argv[1]).with_name("uv2.bmp")
    bmp_pixels = bytes((0, 0, 255, 0, 0, 255, 255, 0, 0, 255, 0, 0))
    uv2_path.write_bytes(b"BM" + pack("<IHHI", 54 + len(bmp_pixels), 0, 0, 54)
                         + pack("<IiiHHIIiiII", 40, 4, 1, 1, 24, 0, len(bmp_pixels), 0, 0, 0, 0)
                         + bmp_pixels)
    uv2_texture = chunk("TEXS", b"uv2.bmp\0" + pack("<ii5f", 0x10001, 2, 0, 0, 1, 1, 0))
    uv2_vertices = chunk("VRTS", pack("<iii", 0, 2, 2) + b"".join(
        pack("<7f", x, y, 0, 0.25, 0.5, 0.75, 0.5) for x, y in ((-1, -1), (0, 1), (1, -1))))
    uv2_mesh = chunk("MESH", pack("<i", 0) + uv2_vertices + chunk("TRIS", pack("<4i", 0, 0, 1, 2)))
    Path(sys.argv[1]).with_name("lightmap_uv2.b3d").write_bytes(
        chunk("BB3D", pack("<i", 1) + uv2_texture + brush + chunk("NODE", header + uv2_mesh)))

# Two raw MD2 frames with one triangle. Model X maps to Blitz +Z.
def md2_frame(delta):
    return pack("<6f16s12B", 1, 1, 1, 0, delta, 0, b"test",
                0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0)


md2 = (pack("<17i", 0x32504449, 8, 16, 16, 52, 0, 3, 3, 1, 0, 2, 68, 68, 80, 92, 196, 196)
       + pack("<6h6H", 0, 0, 16, 0, 0, 16, 0, 1, 2, 0, 1, 2)
       + md2_frame(0) + md2_frame(4))
Path(sys.argv[1]).with_suffix(".md2").write_bytes(md2)
