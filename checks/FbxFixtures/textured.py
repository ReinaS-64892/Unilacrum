# SPDX-License-Identifier: AGPL-3.0-or-later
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

# Share a single file texture between diffuse and emission in the dual cases.
for index, (name, mode, dual, strength) in enumerate([
        ("GlowMap", 2, False, 3), ("GlowDual", 2, True, 0.5),
        ("GlowDark", 2, False, 0), ("GlowLegacy", 1, True, 0)]):
    diffuse = '    C: "OP",950,900,"DiffuseColor"'
    mapped = source.replace(diffuse, (diffuse + "\n" if dual else "") + '    C: "OP",950,900,"EmissiveColor"')
    mapped = mapped.replace('            P: "DiffuseFactor"', f'''            P: "EmissiveColor", "Color", "", "A",0.8,0.25,0.1
            P: "EmissiveFactor", "Number", "", "A",{strength}
            P: "DiffuseFactor"''')
    (root / f"{name}.fbx").write_text(mapped)
    (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 55aabbbbbbbbbbbbbbbbbbbbbbbbbbb{index}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")

# Standard reads tiling and offset directly, including negative and zero axes.
for index, (name, mode, u, v, rotation) in enumerate([
        ("TileDiffuse", 2, 2, 3, 45), ("TileMirror", 1, -2, 0.5, 0),
        ("TileZero", 2, 0, 0, 0), ("GlowTile", 2, 0.5, 3, 90)]):
    text = source.replace('P: "UVSet"', f'''P: "Translation", "Vector3D", "Vector", "",0.25,-0.125,0
            P: "Scaling", "Vector3D", "Vector", "",{u},{v},1
            P: "Rotation", "Vector3D", "Vector", "",0,0,{rotation}
            P: "TextureRotationPivot", "Vector3D", "Vector", "",0.5,0.5,0
            P: "UVSet"''')
    if name == "GlowTile":
        text = text.replace('950,900,"DiffuseColor"', '950,900,"EmissiveColor"')
    (root / f"{name}.fbx").write_text(text)
    (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 55aabbbbbbbbbbbbbbbbbbbbbbbbbb1{index}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")

# Both FBX texture properties feed the same Standard slot. Distinct tiling
# makes the selected connection observable even with the same synthetic PNG.
for index, (name, mode, prop, strength) in enumerate([
        ("BumpNormal", 2, "NormalMap", 0.3), ("BumpZero", 2, "Bump", 0),
        ("BumpBoth", 2, "Both", -1), ("BumpLegacy", 1, "Both", 2)]):
    text = source.replace('P: "DiffuseFactor"', f'''P: "BumpFactor", "Number", "", "A",{strength}
            P: "DiffuseFactor"''').replace('P: "UVSet"', '''P: "Scaling", "Vector3D", "Vector", "",2,3,1
            P: "Translation", "Vector3D", "Vector", "",0.25,-0.125,0
            P: "UVSet"''')
    if prop == "Both":
        extra = text[text.index("    Texture: 950"):text.index("    Material: 900")]
        extra = extra.replace("950", "952").replace("2,3,1", "4,5,1")
        text = text.replace("    Material: 900", extra + "    Material: 900")
        text = text.replace('    C: "OO",951,950', '''    C: "OO",951,950
    C: "OO",951,952
    C: "OP",952,900,"Bump"''')
        prop = "NormalMap"
    text = text.replace('950,900,"DiffuseColor"', f'950,900,"{prop}"')
    (root / f"{name}.fbx").write_text(text)
    (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 55aabbbbbbbbbbbbbbbbbbbbbbbbbb2{index}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")

# Standard ignores these image slots but TransparentColor still enables blending.
phong = (root / "TileDiffuse.fbx").read_text().replace('"lambert"', '"phong"')
for index, prop in enumerate(("SpecularColor", "SpecularFactor", "Shininess", "ShininessExponent",
                              "ReflectionColor", "ReflectionFactor", "TransparentColor", "TransparencyFactor",
                              "Opacity", "AmbientColor", "AmbientFactor", "DiffuseFactor", "EmissiveFactor",
                              "DisplacementColor", "VectorDisplacementColor")):
    for mode in (1, 2):
        name = f"TexSlot{mode}{prop}"
        (root / f"{name}.fbx").write_text(phong.replace('950,900,"DiffuseColor"', f'950,900,"{prop}"'))
        (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 77cd{index:027d}{mode}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")
