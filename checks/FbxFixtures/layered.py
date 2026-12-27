# SPDX-License-Identifier: AGPL-3.0-or-later
"""Compare direct and layered texture connections with different tiling and order."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
source = (root / "TileDiffuse.fbx").read_text()
(root / "Upper.png").write_bytes((root / "Grid.png").read_bytes())
second = source[source.index("    Video: 951"):source.index("    Material: 900")]
second = second.replace("951", "953").replace("950", "952").replace("Grid", "Upper").replace("2,3,1", "4,5,1")
source = source.replace("    Count: 6\n    ObjectType:", "    Count: 8\n    ObjectType:")
for kind in ("Video", "Texture"):
    source = source.replace(f'ObjectType: "{kind}" {{\n        Count: 1', f'ObjectType: "{kind}" {{\n        Count: 2')
direct = source.replace("Objects:  {", "Objects:  {\n" + second)
source = source.replace("    Count: 8\n    ObjectType:", "    Count: 9\n    ObjectType:")
source = source.replace('    ObjectType: "Texture"', '    ObjectType: "LayeredTexture" {\n        Count: 1\n    }\n    ObjectType: "Texture"')
source = source.replace("Objects:  {", '''Objects:  {
    LayeredTexture: 954, "LayeredTexture::Layers", "" {
        Version: 100
        BlendModes: *2 {
            a: 0,0
        }
        Alphas: *2 {
            a: 1,0.5
        }
    }
''' + second)


def connect(a, b):
    return source.replace('    C: "OP",950,900,"DiffuseColor"', f'''    C: "OO",953,952
    C: "OO",{a},954
    C: "OO",{b},954
    C: "OP",954,900,"DiffuseColor"''')


for mode in (1, 2):
    for reverse in (0, 1):
        a, b = (952, 950) if reverse else (950, 952)
        name = f"Layered{mode}{reverse}"
        text = connect(a, b)
        (root / f"{name}.fbx").write_text(text)
        (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 7abc00000000000000000000000000{mode}{reverse}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")

# Direct diffuse binding must survive an unrelated layered connection.
for prop in ("EmissiveColor", "NormalMap", "Bump"):
    mixed = connect(952, 950).replace('954,900,"DiffuseColor"', f'954,900,"{prop}"\n    C: "OP",950,900,"DiffuseColor"')
    (root / f"Layered{prop}.fbx").write_text(mixed)

# Two direct connections to a single material property.
for mode in (1, 2):
    for reverse in (0, 1):
        a, b = (952, 950) if reverse else (950, 952)
        for index, prop in enumerate(("DiffuseColor", "EmissiveColor", "NormalMap", "Bump")):
            name = f"Direct{prop}{mode}{reverse}"
            text = direct.replace('    C: "OP",950,900,"DiffuseColor"', f'''    C: "OO",953,952
    C: "OP",{a},900,"{prop}"
    C: "OP",{b},900,"{prop}"''')
            (root / f"{name}.fbx").write_text(text)
            (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 7def0000000000000000000000000{index}{mode}{reverse}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")

# Direct files have priority over layers, including empty ones.
layer = '    C: "OP",954,900,"DiffuseColor"'
file_link = '    C: "OP",952,900,"DiffuseColor"'
full = connect(950, 952)
empty = full.replace('    C: "OO",950,954\n    C: "OO",952,954\n', '')
empty = empty[:empty.index("        BlendModes:")] + empty[empty.index("    }\n    Video: 953"):]
for index, (kind, data) in enumerate([
        ("First", full.replace(layer, layer + "\n" + file_link)),
        ("Last", full.replace(layer, file_link + "\n" + layer)),
        ("Empty", empty),
        ("EmptyGlow", empty.replace('954,900,"DiffuseColor"', '954,900,"EmissiveColor"')),
        ("EmptyDirect", empty.replace(layer, layer + "\n" + file_link))]):
    for mode in (1, 2):
        name = f"MixedMap{kind}{mode}"
        (root / f"{name}.fbx").write_text(data)
        (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 73ef{index:027d}{mode}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")
