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
