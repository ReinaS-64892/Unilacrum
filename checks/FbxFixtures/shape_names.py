# SPDX-License-Identifier: AGPL-3.0-or-later
"""Variants of the two-channel LaterSplit fixture for Unity name and weight comparison."""
from pathlib import Path
import sys

source, output = map(Path, sys.argv[1:])
data = source.read_text()
for value in (25, 75):
    data = data.replace("DeformPercent: 0", f"DeformPercent: {value}", 1)
unnamed = data.replace("SubDeformer::Raise", "SubDeformer::").replace("SubDeformer::Bend", "SubDeformer::")
(output / "ShapeFallback.fbx").write_text(unnamed)

for field, weight in [(25, 35), (75, 65)]:
    data = data.replace(f"DeformPercent: {field}", f'''Properties70:  {{
            P: "DeformPercent", "Number", "", "A",{weight}
        }}
        DeformPercent: {field}''')
(output / "ShapeWeights.fbx").write_text(data)

# Same-named properties are percentages. Mesh wins over model even at zero,
# and model wins over the per-channel property. The channel scalar on its own
# is covered by ShapeFallback.
named = data.replace('        Vertices: *15 {', '''        Properties70:  {
            P: "Raise", "Number", "", "A",0
        }
        Vertices: *15 {''', 1).replace('            P: "Lcl Translation", "Lcl Translation", "", "A",0,400,0', '''
            P: "Raise", "Number", "", "A",90
            P: "Bend", "Number", "", "A",54
            P: "Lcl Translation", "Lcl Translation", "", "A",0,400,0''')
assert 'P: "Raise", "Number", "", "A",0' in named and 'P: "Bend"' in named
(output / "ShapeNamedWeights.fbx").write_text(named)
for i, (suffix, version, enabled) in enumerate([
    ("Old", 22101, None), ("New", 22102, None), ("Off", 22200, 0), ("On", 21300, 1)
]):
    name = output / f"ShapeWeights{suffix}.fbx"
    name.write_text(named)
    meta = f"fileFormatVersion: 2\nguid: b471c5e98887486798477698ab8961f{i}\nModelImporter:\n  serializedVersion: {version}\n"
    if enabled is not None:
        meta += f"  importBlendShapeDeformPercent: {enabled}\n"
    Path(str(name) + ".meta").write_text(meta)

# A separate FBX blend deformer references the second channel with the same name.
data = data.replace("SubDeformer::Bend", "SubDeformer::Raise")
data = data.replace("Count: 17", "Count: 18").replace("Count: 6", "Count: 7")
data = data.replace("}\nConnections:", '''    Deformer: 941, "Deformer::Extra", "BlendShape" {
        Version: 100
    }
}
Connections:''').replace('942,931', '942,941\n    C: "OO",941,98765')
(output / "SharedName.fbx").write_text(data)
