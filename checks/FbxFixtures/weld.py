# SPDX-License-Identifier: AGPL-3.0-or-later
"""Shared edge with continuous UVs, then a seam at one endpoint."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
source = (root / "Sample.fbx").read_text()
start = source.index("        Vertices:")
end = source.index("    Model:", start)
geometry = """        Vertices: *12 {
            a: 0,0,0,100,0,0,0,100,0,100,100,0
        }
        PolygonVertexIndex: *6 {
            a: 0,1,-3,2,1,-4
        }
        GeometryVersion: 124
        LayerElementNormal: 0 {
            Version: 101
            Name: ""
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "Direct"
            Normals: *18 {
                a: 0,0,1,0,0,1,0,0,1,0,0,1,0,0,1,0,0,1
            }
        }
        LayerElementUV: 0 {
            Version: 101
            Name: "UVMap"
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "IndexToDirect"
            UV: *10 {
                a: 0,0,1,0,0,1,1,1,0.25,1
            }
            UVIndex: *6 {
                a: 0,1,2,2,1,3
            }
        }
        Layer: 0 {
            Version: 100
            LayerElement: {
                Type: "LayerElementNormal"
                TypedIndex: 0
            }
            LayerElement: {
                Type: "LayerElementUV"
                TypedIndex: 0
            }
        }
    }
"""
(root / "Weld.fbx").write_text(source[:start] + geometry + source[end:])
(root / "Seam.fbx").write_text(source[:start] + geometry.replace("0,1,2,2,1,3", "0,1,2,4,1,3") + source[end:])

# The same position and two nearly equal, but distinct, corner attributes.
# Keep one case on either side of the observed import boundary.
for name, offset in [("NearUV", 0.001), ("FarUV", 0.00101)]:
    changed = geometry.replace("0,1,2,2,1,3", "0,1,2,4,1,3").replace("0.25,1", f"{offset},1")
    (root / f"{name}.fbx").write_text(source[:start] + changed + source[end:])

# Quantization applies before welding, including alpha and clamped components.
for name, color in [("ColorMerge", "0.502,0,1,0.301"), ("ColorSplit", "0.4999,0,1,0.3"),
                    ("AlphaSplit", "0.5,0,1,0.2999")]:
    values = ["0.5,-0.1,1.1,0.3"] * 6
    values[3] = color
    layer = """        LayerElementColor: 0 {
            Version: 101
            Name: "Colors"
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "Direct"
            Colors: *24 {
                a: %s
            }
        }
""" % ",".join(values)
    changed = geometry.replace("        Layer: 0", layer + "        Layer: 0")
    changed = changed.replace("            Version: 100", """            Version: 100
            LayerElement: {
                Type: "LayerElementColor"
                TypedIndex: 0
            }""")
    (root / f"{name}.fbx").write_text(source[:start] + changed + source[end:])

# Tilting around X keeps the tangent fixed and isolates the normal comparison.
for name, y in [("NormalInside", 0.048045), ("NormalOutside", 0.048052)]:
    values = ["0,0,1"] * 6
    values[3] = f"0,{y},1"
    changed = geometry.replace(",".join(["0,0,1"] * 6), ",".join(values))
    (root / f"{name}.fbx").write_text(source[:start] + changed + source[end:])

for name, x in [("NearNormal", 0.047), ("FarNormal", 0.049)]:
    values = ["0,0,1"] * 6
    values[3] = f"{x},0,1"
    changed = geometry.replace(",".join(["0,0,1"] * 6), ",".join(values))
    (root / f"{name}.fbx").write_text(source[:start] + changed + source[end:])

# Skew tests tangent averaging. Mirror reverses the second triangle's handedness.
for name, corner in [("Skew", "1.85,0.45"), ("Mirror", "0.1,0.2")]:
    changed = geometry.replace("1,1,0.25,1", f"{corner},0.25,1")
    (root / f"{name}.fbx").write_text(source[:start] + changed + source[end:])

# A small change at one endpoint breaks MikkTSpace adjacency. Both endpoints
# then get independent tangents, which may or may not be close enough to weld.
for name, v in [("SplitEdge", 1.055), ("SmoothEdge", 1.045),
                ("TangentInside", 1.05047), ("TangentOutside", 1.05050)]:
    changed = geometry.replace("1,1,0.25,1", f"1,{v},0.25,1")
    values = ["0,0,1"] * 6
    values[3] = "0.000001,0,1"
    changed = changed.replace(",".join(["0,0,1"] * 6), ",".join(values))
    (root / f"{name}.fbx").write_text(source[:start] + changed + source[end:])

# Both triangles have the same tangent axis. Only the bitangent flips.
hand = geometry.replace("100,100,0", "100,-100,0").replace("0,1,-3,2,1,-4", "0,1,-3,0,3,-2")
hand = hand.replace("0,1,2,2,1,3", "0,1,2,0,3,1")
(root / "Opposite.fbx").write_text(source[:start] + hand + source[end:])
(root / "Degenerate.fbx").write_text(source[:start] + hand.replace("1,1,0.25,1", "1,0,0.25,1") + source[end:])
(root / "Collapsed.fbx").write_text(source[:start] + hand.replace("0,1,2,0,3,1", "0,0,0,0,0,0") + source[end:])

# Disabling weld still shares corners within a control point.
for i, source_name in enumerate(("Weld", "NearUV", "Seam", "Mirror")):
    path = root / f"Unmerged{source_name}.fbx"
    path.write_text((root / f"{source_name}.fbx").read_text())
    path.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 95ba73edc61a46e68c51bed1101a2a0{i}
ModelImporter:
  serializedVersion: 22200
  meshes:
    weldVertices: 0
""")

# Different triangle areas and corner angles distinguish all weighting rules.
tilted = (root / "Weld.fbx").read_text().replace("100,100,0", "150,120,100")
cases = [(str(mode), mode, 0, 80) for mode in range(5)]
cases += [("Sharp", 4, 2, 10), ("None", 4, 3, 80), ("NoGroups", 4, 1, 80),
          ("Groups", 4, 1, 10), ("Missing", 4, 0, 80), ("HardGroups", 4, 0, 80)]

# Adjacent face angles are 36.87 degrees, but the outer faces differ by 50.21.
fan = (root / "Weld.fbx").read_text()
fan = fan.replace("Vertices: *12", "Vertices: *15").replace("100,0,0,0,100,0,100,100,0", "100,0,75,0,100,0,-100,0,0,0,-100,75")
fan = fan.replace("PolygonVertexIndex: *6", "PolygonVertexIndex: *9").replace("0,1,-3,2,1,-4", "0,1,-3,0,2,-4,0,3,-5")
fan = fan.replace("Normals: *18", "Normals: *27").replace("0,0,1," * 5+"0,0,1", "0,0,1," * 8+"0,0,1")
fan = fan.replace("0,0,1,0,0,1,1,1,0.25,1", "0,0,1,0,0,1,-1,0,0,-1").replace("UVIndex: *6", "UVIndex: *9").replace("0,1,2,2,1,3", "0,1,2,0,2,3,0,3,4")
cases += [("FanLegacy", 0, 2, 40), ("FanSharp", 4, 2, 20), ("FanChain", 4, 2, 40),
          ("FanPoint", 4, 2, 60), ("FanSplit", 4, 2, 40)]
for index, (suffix, mode, smoothing, angle) in enumerate(cases):
    model = root / f"CalcNormal{suffix}.fbx"
    text = fan if suffix.startswith("Fan") else tilted
    if suffix in ("FanPoint", "FanSplit"):
        # Duplicate the endpoint of one edge, then optionally move it off the edge.
        y = 120 if suffix == "FanPoint" else 100
        text = text.replace("Vertices: *15", "Vertices: *18").replace("0,-100,75", f"0,-100,75,0,{y},0")
        text = text.replace("0,2,-4", "0,5,-4")
    if suffix in ("Groups", "HardGroups"):
        text = text.replace("        Layer: 0 {", """        LayerElementSmoothing: 0 {
            Version: 102
            Name: ""
            MappingInformationType: "ByPolygon"
            ReferenceInformationType: "Direct"
            Smoothing: *2 {
                a: MASKS
            }
        }
        Layer: 0 {""".replace("MASKS", "1,2" if suffix == "Groups" else "0,0")).replace('                Type: "LayerElementNormal"', '''                Type: "LayerElementSmoothing"
                TypedIndex: 0
            }
            LayerElement: {
                Type: "LayerElementNormal"''')
    if suffix == "Missing":
        text = text[:text.index("        LayerElementNormal:")] + text[text.index("        LayerElementUV:"):]
        text = text.replace('''            LayerElement: {
                Type: "LayerElementNormal"
                TypedIndex: 0
            }
''', "")
    model.write_text(text)
    model.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 99aabbbbbbbbbbbbbbbbbbbbbbbb{index:04x}
ModelImporter:
  serializedVersion: 22200
  tangentSpace:
    normalImportMode: {int(suffix != "Missing")}
    normalCalculationMode: {mode}
    normalSmoothingSource: {smoothing}
    normalSmoothAngle: {angle}
""")

# Three or four faces sharing edge 0-1. A and C run forward, B and D
# backward. AB and CD pass the 30-degree cutoff, CB does not.
for index, (order, angle) in enumerate([("ACB", 30), ("CAB", 30), ("ABCD", 30),
                                        ("ACBD", 30), ("ACDB", 30), ("ACDB", 80)]):
    points = ["0,0,0", "100,0,0", "0,100,0", "0,-100,40", "0,100,100", "0,-100,-30"]
    faces = {"A": (0, 1, 2), "B": (1, 0, 3), "C": (0, 1, 4), "D": (1, 0, 5)}
    count = len(order) * 3
    vertices = points[:len(order) + 2]
    polygons = []
    uvs = []
    for face in order:
        a, b, c = faces[face]
        polygons.extend([a, b, -c - 1])
        uvs.extend([a, b, 2 + a])
    text = (root / "Weld.fbx").read_text()
    text = text.replace("Vertices: *12", f"Vertices: *{3*len(vertices)}")
    text = text.replace("0,0,0,100,0,0,0,100,0,100,100,0", ",".join(vertices))
    text = text.replace("PolygonVertexIndex: *6", f"PolygonVertexIndex: *{count}")
    text = text.replace("0,1,-3,2,1,-4", ",".join(map(str, polygons)))
    text = text.replace("Normals: *18", f"Normals: *{3*count}")
    text = text.replace(",".join(["0,0,1"] * 6), ",".join(["0,0,1"] * count))
    text = text.replace("UVIndex: *6", f"UVIndex: *{count}").replace("0,1,2,2,1,3", ",".join(map(str, uvs)))
    text = text.replace("1,1,0.25,1", "0,-1,0,1")
    model = root / f"CalcNormalEdge{order}{angle}.fbx"
    model.write_text(text)
    model.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 94aabbbbbbbbbbbbbbbbbbbbbbbb{index:04x}
ModelImporter:
  serializedVersion: 22200
  tangentSpace:
    normalImportMode: 1
    normalCalculationMode: 4
    normalSmoothingSource: 2
    normalSmoothAngle: {angle}
""")
