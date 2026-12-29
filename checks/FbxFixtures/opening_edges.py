# SPDX-License-Identifier: AGPL-3.0-or-later
"""Collapse a UV seam in the rest pose, then vary its two control points."""
from pathlib import Path
import sys

source, output = map(Path, sys.argv[1:])
mesh = source.read_text()
mesh = mesh.replace("-100,0,0,0,-100,0", "-100,0,0,-100,0,0")
# Adjacent triangles keep points 3 and 4 in use even if the seam is culled.
mesh = mesh.replace("PolygonVertexIndex: *6", "PolygonVertexIndex: *12")
mesh = mesh.replace("0,3,-5", "0,3,-5,2,1,-4,2,4,-1")
mesh = mesh.replace("Normals: *18", "Normals: *36")
mesh = mesh.replace(",".join(["0,0,1"] * 6), ",".join(["0,0,1"] * 12))
mesh = mesh.replace("UVIndex: *6", "UVIndex: *12")
mesh = mesh.replace("0,1,2,0,3,4", "0,1,2,0,3,4,2,1,3,2,4,0")
assert "-100,0,0,-100,0,0" in mesh and "0,3,-5,2,1,-4" in mesh
(output / "EdgeStatic.fbx").write_text(mesh)

skin = mesh.replace("Indexes: *2 {\n            a: 0,1", "Indexes: *3 {\n            a: 0,1,3")
skin = skin.replace("Weights: *2 {\n            a: 1,0.5", "Weights: *3 {\n            a: 1,0.5,0.5")
skin = skin.replace("a: 0.5,1,1,1\n", "a: 0.5,1,0.5,1\n")
(output / "EdgeSkin.fbx").write_text(skin)

for name, y in [("Tiny", "0.000001"), ("Shape", "0.0000011")]:
    shape = mesh.replace("Indexes: *1 {\n            a: 1", "Indexes: *1 {\n            a: 3", 1)
    shape = shape.replace("a: 0,3,0\n", f"a: 0,{y},0\n", 1)
    (output / f"Edge{name}.fbx").write_text(shape)
