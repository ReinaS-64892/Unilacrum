# SPDX-License-Identifier: AGPL-3.0-or-later
from pathlib import Path
import sys


root = Path(sys.argv[1])
cases = [
    ("q", [0]), ("qt", [0, 0]), ("tq", [0, 0]),
    ("qt", [0, 1]), ("tq", [0, 1]),
    ("qttq", [1, 1, 0, 0]), ("tqtq", [0, 1, 1, 0]), ("qqtt", [1, 0, 0, 1]),
    ("q", [0]), ("q", [0]),
]


def array(label, values):
    return f"        {label}: *{len(values)} {{\n            a: {','.join(map(str, values))}\n        }}\n"


text = (root / "Multi.fbx").read_text()
start = text.index("        Vertices: ")
end = text.index("    Model: 1,")
for i, (faces, slots) in enumerate(cases):
    vertices = []
    indices = []
    for j, face in enumerate(faces):
        corners = [(0, 0), (1, 0), (1, 1), (0, 1)]
        for x, y in corners[:4 if face == "q" else 3]:
            indices.append(len(vertices) // 3)
            vertices.extend([(j * 2 + x) * 100, y * 100, 0])
        indices[-1] = ~indices[-1]
    mesh = array("Vertices", vertices) + array("PolygonVertexIndex", indices) + '''        GeometryVersion: 124
        LayerElementMaterial: 0 {
            Version: 101
            Name: ""
            MappingInformationType: "ByPolygon"
            ReferenceInformationType: "IndexToDirect"
''' + array("Materials", slots) + '''        }
        Layer: 0 {
            Version: 100
            LayerElement: {
                Type: "LayerElementMaterial"
                TypedIndex: 0
            }
        }
    }
'''
    if i >= 8:
        # Fold UVs across the diagonal, with calculated and MikkTSpace tangents.
        mesh = mesh.replace("        Layer: 0 {", """        LayerElementUV: 0 {
            Version: 101
            Name: "UV0"
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "Direct"
            UV: *8 {
                a: 0,0,1,0,0,1,1,1
            }
        }
        Layer: 0 {""").replace('Type: "LayerElementMaterial"', """Type: "LayerElementUV"
                TypedIndex: 0
            }
            LayerElement: {
                Type: "LayerElementMaterial" """)
    path = root / f'KeepQuad{i}.fbx'
    path.write_text(text[:start] + mesh + text[end:])
    path.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 98fd000000000000000000000000000{i}
ModelImporter:
  serializedVersion: 22200
  meshes:
    keepQuads: 1
  tangentSpace:
    tangentImportMode: {1 if i == 8 else 3}
""")
