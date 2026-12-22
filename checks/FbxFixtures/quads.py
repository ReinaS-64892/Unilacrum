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
