# SPDX-License-Identifier: AGPL-3.0-or-later
"""Named LOD renderers sharing a triangle at different positions."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
source = (root / "Sample.fbx").read_text()
pair = ["Body_LOD0", "Body_LOD1"]
cases = {
    "Space": ["A_LOD 0", "B_LOD  +1"],
    "Order": ["Z_LOD0", "A_LOD0", "B_LOD1"],
    "Deep": ["Z_LOD0", "A_LOD0", "B_LOD1"],
    "Signed": ["A_LOD-0", "B_LOD+1", "C_LOD-1"],
    "Diff": ["Hat_LOD0", "Body_LOD1"],
    "Bare": ["LOD0", "LOD1"],
    "NoUnder": ["BodyLOD0", "BodyLOD1"],
    "More": ["Body_LOD0x", "Body_LOD1x"],
    "Missing": pair + ["Body_LOD3"],
    "Partial": pair + ["Hat_LOD0"],
    "Nested": pair,
    "Parent": ["MeshA", "MeshB"],
    "Digit": ["Body_LOD00", "Body_LOD01"],
    "NoZero": ["Body_LOD1", "Body_LOD2"],
    "Gap": ["Body_LOD0", "Body_LOD2"],
    "Low": ["Body_lod0", "Body_lod1"],
    "Other": pair + ["Hat_LOD0", "Hat_LOD1"],
}
for count in range(1, 10):
    cases[str(count)] = [f"Body_LOD{i}" for i in range(count)]

for name, levels in cases.items():
    models = ""
    links = ""
    for i, label in enumerate(levels, 4):
        models += f'''    Model: {i}, "Model::{label}", "Mesh" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Translation", "Lcl Translation", "", "A",0,{i*100},0
        }}
    }}
'''
        parent = i - 2 if name == "Parent" else 2 if name == "Nested" else 1
        links += f'    C: "OO",{i},{parent}\n    C: "OO",98765,{i}\n'
    text = source[:source.index('    Model: 4,')] + models
    text += source[source.index('}\nConnections:'):source.index('    C: "OO",4,1')] + links + '}\n'
    if name == "Deep":
        text = text.replace('"OO",5,1', '"OO",5,3')
    if name == "Parent":
        text = text.replace('",3,2', '",3,1').replace('::Arm', '::Arm_LOD0').replace('::Tip', '::Tip_LOD1')
    (root / f"Level{name}.fbx").write_text(text.replace('Count: 4', f'Count: {3 + len(levels)}'))

for i, heights in enumerate([[.7, .4, .05], [.6, .3], [.7, .4, .2, .1], [.1, .2, 0], [1.2, .5, -.1]]):
    model = root / f"LevelCustom{i}.fbx"
    model.write_bytes((root / "Level3.fbx").read_bytes())
    model.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 74cd000000000000000000000000022{i}
ModelImporter:
  serializedVersion: 22200
  meshes:
    lODScreenPercentages:
""" + "".join(f"    - {value}\n" for value in heights))

# Exercise FBX LodGroup attributes independently of Unity's renderer naming convention.
for i in range(8):
    named, nested, percentage = i & 1, i & 2, i & 4
    text = (root / "Level3.fbx").read_text()
    if not named:
        text = text.replace("Body_LOD", "Piece")
    parent = 2 if nested else 1
    if nested:
        text = text.replace('"OO",3,2', '"OO",3,1')
        for child in range(4, 7):
            text = text.replace(f'"OO",{child},1', f'"OO",{child},2')
    name = "Arm" if nested else "Rig"
    text = text.replace(f'"Model::{name}", "Null"', f'"Model::{name}", "LodGroup"')
    text = text.replace('    Count: 3\n', '''    Count: 4
    ObjectType: "NodeAttribute" {
        Count: 1
    }
''', 1)
    text = text.replace('    Model: 1,', f'''    NodeAttribute: 77, "NodeAttribute::Levels", "LodGroup" {{
        Properties70:  {{
            P: "ThresholdsUsedAsPercentage", "bool", "", "",{int(bool(percentage))}
            P: "Thresholds", "Compound", "", ""
            P: "Thresholds|Level0", "Distance", "", "",{70 if percentage else 200},"cm"
            P: "Thresholds|Level1", "Distance", "", "",{30 if percentage else 500},"cm"
        }}
    }}
    Model: 1,''')
    text = text.replace('    C: "OO",1,0', f'    C: "OO",77,{parent}\n    C: "OO",1,0')
    (root / f"LevelNative{i}.fbx").write_text(text)
