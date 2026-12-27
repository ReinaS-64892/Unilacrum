# SPDX-License-Identifier: AGPL-3.0-or-later
"""Two weighted sources on a translated, rotated and scaled mesh."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
base = (root / "Sample.fbx").read_text()
base = base.replace('    Count: 3\n', '''    Count: 4
    ObjectType: "Constraint" {
        Count: 1
    }
''')
base = base.replace('",0,400,0', '''",0,400,0
            P: "Lcl Rotation", "Lcl Rotation", "", "A",10,20,30
            P: "Lcl Scaling", "Lcl Scaling", "", "A",1.2,1.3,1.4''')
marker = '}\nConnections:  {\n'
links = '''    C: "OP",4,99,"Constrained Object"
    C: "OP",2,99,"Source"
    C: "OP",3,99,"Source"
'''
kinds = ["Position From Positions", "Rotation From Rotations", "Scale From Scales"]
for i, kind in enumerate(kinds * 4):
    properties = "" if i < 3 else f'''            P: "Active", "bool", "", "",{int(i >= 9)}
            P: "Lock", "bool", "", "",0
            P: "Weight", "Number", "", "A",65
            P: "Arm.Weight", "Number", "", "A",30
            P: "Tip.Weight", "Number", "", "A",70
            P: "AffectY", "bool", "", "",0
            P: "Translation", "Vector3D", "Vector", "",10,20,30
            P: "Rotation", "Vector3D", "Vector", "",10,20,30
            P: "Scaling", "Vector3D", "Vector", "",2,3,4
'''
    obj = f'''    Constraint: 99, "Constraint::Follow", "{kind}" {{
        Type: "{kind}"
        MultiLayer: 0
        Properties70:  {{
{properties}        }}
    }}
'''
    (root / f"Follow{i}.fbx").write_text(base.replace(marker, obj + marker + links))
    (root / f"Follow{i}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 20ff00000000000000000000000000{i:02}
ModelImporter:
  serializedVersion: 22200
  animations:
    importConstraints: {int(i // 3 != 1)}
  importAnimation: {int(i < 9)}
""")

for i in range(12, 22):
    parent = i < 16
    kind = "Parent-Child" if parent else "Aim"
    connections = links.replace('"Source"', '"Source (Parent)"' if parent else '"Aim At Object"')
    if parent:
        connections = connections.replace("Constrained Object", "Constrained object (Child)")
    elif i in (17, 18):
        connections += '    C: "OP",1,99,"World Up Object"\n'
    properties = "" if i in (12, 21) else f'''            P: "Weight", "Number", "", "A",65
            P: "Arm.Weight", "Number", "", "A",30
            P: "Tip.Weight", "Number", "", "A",70
            P: "AffectTranslationX", "bool", "", "",0
            P: "AffectRotationY", "bool", "", "",0
            P: "Arm.Offset T", "Vector3D", "Vector", "",10,20,30
            P: "Arm.Offset R", "Vector3D", "Vector", "",10,20,30
            P: "Tip.Offset T", "Vector3D", "Vector", "",-40,50,60
            P: "Tip.Offset R", "Vector3D", "Vector", "",40,-50,60
            P: "AffectY", "bool", "", "",0
            P: "AimVector", "Vector3D", "Vector", "",1,2,3
            P: "UpVector", "Vector3D", "Vector", "",4,5,6
            P: "WorldUpType", "enum", "", "",{max(0, i - 16)}
            P: "WorldUpVector", "Vector3D", "Vector", "",7,8,9
            P: "RotationOffset", "Vector3D", "Vector", "",10,20,30
'''
    obj = f'''    Constraint: 99, "Constraint::Follow", "{kind}" {{
        Type: "{kind}"
        MultiLayer: 0
        Properties70:  {{
{properties}        }}
    }}
'''
    asset = root / f"Follow{i}.fbx"
    asset.write_text(base.replace(marker, obj + marker + connections))
    asset.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 20ff00000000000000000000000000{i:02}
ModelImporter:
  serializedVersion: 22200
  animations:
    importConstraints: {int(i != 15)}
  meshes:
    globalScale: {2 if i == 14 else 1}
""")
