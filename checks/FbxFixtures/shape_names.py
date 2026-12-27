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

# A separate FBX blend deformer references the second channel with the same name.
data = data.replace("SubDeformer::Bend", "SubDeformer::Raise")
data = data.replace("Count: 17", "Count: 18").replace("Count: 6", "Count: 7")
data = data.replace("}\nConnections:", '''    Deformer: 941, "Deformer::Extra", "BlendShape" {
        Version: 100
    }
}
Connections:''').replace('942,931', '942,941\n    C: "OO",941,98765')
(output / "SharedName.fbx").write_text(data)
