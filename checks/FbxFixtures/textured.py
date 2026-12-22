"""Synthetic texture connection and a 2x2 RGBA PNG with four distinct colors."""
from pathlib import Path
import struct
import sys
import zlib

root = Path(sys.argv[1])
source = (root / "Colored.fbx").read_text()
source = source.replace("    Count: 4\n    ObjectType:", "    Count: 6\n    ObjectType:", 1)
source = source.replace('    ObjectType: "Material"', '''    ObjectType: "Texture" {
        Count: 1
    }
    ObjectType: "Video" {
        Count: 1
    }
    ObjectType: "Material"''')
source = source.replace("Objects:  {", '''Objects:  {
    Video: 951, "Video::Grid", "Clip" {
        Type: "Clip"
        Filename: "Grid.png"
        RelativeFilename: "Grid.png"
    }
    Texture: 950, "Texture::Grid", "" {
        Type: "TextureVideoClip"
        Version: 202
        TextureName: "Texture::Grid"
        Media: "Video::Grid"
        FileName: "Grid.png"
        RelativeFilename: "Grid.png"
        Properties70:  {
            P: "UVSet", "KString", "", "", "UVMap"
            P: "WrapModeU", "enum", "", "",1
            P: "WrapModeV", "enum", "", "",0
        }
    }''')
source = source.replace("Connections:  {", '''Connections:  {
    C: "OO",951,950
    C: "OP",950,900,"DiffuseColor"''')
(root / "Textured.fbx").write_text(source)


def chunk(tag, data):
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))


pixels = bytes.fromhex("00 ff0000ff 00ff00ff 00 0000ffff ffffffff")
(root / "Grid.png").write_bytes(b"\x89PNG\r\n\x1a\n" +
    chunk(b"IHDR", struct.pack(">IIBBBBB", 2, 2, 8, 6, 0, 0, 0)) +
    chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b""))
