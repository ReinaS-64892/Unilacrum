# SPDX-License-Identifier: AGPL-3.0-or-later
"""Vary the geometric diagonal independently from the texture coordinates."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
base = (root / "Weld.fbx").read_text()
base = base.replace("PolygonVertexIndex: *6", "PolygonVertexIndex: *4").replace("0,1,-3,2,1,-4", "0,1,2,-4")
base = base.replace("Normals: *18", "Normals: *12").replace(",".join(["0,0,1"]*6), ",".join(["0,0,1"]*4))
base = base.replace("UVIndex: *6", "UVIndex: *4").replace("0,1,2,2,1,3", "0,1,3,2")
for name, corner in [("Square", "100,100,0"), ("Wide", "180,110,0"), ("Short", "75,80,0"),
                     ("Bent", "100,100,130"), ("Concave", "30,25,0")]:
    text = base.replace("0,100,0,100,100,0", corner + ",0,100,0")
    (root / f"Quad{name}.fbx").write_text(text)
    rotated = text.replace("0,1,2,-4", "1,2,3,-1").replace("0,1,3,2", "1,3,2,0")
    (root / f"Quad{name}Rotated.fbx").write_text(rotated)

# A triangle sharing one edge distinguishes the quad area from the area
# of either triangle produced by the diagonal split.
s = (root / "QuadBent.fbx").read_text()
s = s.replace("Vertices: *12", "Vertices: *15").replace("100,130,0,100,0", "100,130,0,100,0,0,-100,0")
s = s.replace("PolygonVertexIndex: *4", "PolygonVertexIndex: *7").replace("0,1,2,-4", "0,1,2,-4,1,0,-5")
s = s.replace("Normals: *12", "Normals: *21").replace(",".join(["0,0,1"] * 4),",".join(["0,0,1"] * 7))
s = s.replace("0.25,1", "0,-1").replace("UVIndex: *4", "UVIndex: *7").replace("0,1,3,2", "0,1,3,2,1,0,4")
for mode, angle in [(m, 80) for m in range(5)] + [(4, 10)]:
    model = root / f"QuadNormals{mode}_{angle}.fbx"
    model.write_text(s)
    model.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 7aaabbbbbbbbbbbbbbbbbbbbbbbbb{mode}{angle}
ModelImporter:
  serializedVersion: 22200
  tangentSpace:
    normalImportMode: 1
    normalCalculationMode: {mode}
    normalSmoothingSource: 2
    normalSmoothAngle: {angle}
""")
