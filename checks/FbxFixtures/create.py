# SPDX-License-Identifier: AGPL-3.0-or-later
"""Write only synthetic ASCII FBX, varying one property at a time."""
from pathlib import Path
import sys

def write(path, names, parents, offset=0):
    def model(i):
        return i + offset if i else 0

    text = """; FBX 7.4.0 project file
FBXHeaderExtension:  {
    FBXHeaderVersion: 1003
    FBXVersion: 7400
}
GlobalSettings:  {
    Version: 1000
    Properties70:  {
        P: "UpAxis", "int", "Integer", "",1
        P: "UpAxisSign", "int", "Integer", "",1
        P: "FrontAxis", "int", "Integer", "",2
        P: "FrontAxisSign", "int", "Integer", "",-1
        P: "CoordAxis", "int", "Integer", "",0
        P: "CoordAxisSign", "int", "Integer", "",1
        P: "UnitScaleFactor", "double", "Number", "",1
    }
}
Documents:  {
    Count: 1
    Document: 98766, "Scene", "Scene" {
        RootNode: 0
    }
}
Definitions:  {
    Version: 100
    Count: 3
    ObjectType: "GlobalSettings" {
        Count: 1
    }
    ObjectType: "Geometry" {
        Count: 1
    }
    ObjectType: "Model" {
        Count: 4
    }
}
Objects:  {
    Geometry: 98765, "Geometry::Triangle", "Mesh" {
        Vertices: *9 {
            a: 0,0,0,100,0,0,0,100,0
        }
        PolygonVertexIndex: *3 {
            a: 0,1,-3
        }
        GeometryVersion: 124
    }
"""
    for i, name in enumerate(names,1):
        kind = "Mesh" if name == "Body" else "Null"
        text += f'''    Model: {model(i)}, "Model::{name}", "{kind}" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Translation", "Lcl Translation", "", "A",0,{i*100},0
        }}
    }}
'''
    text += "}\nConnections:  {\n"
    for i, parent in enumerate(parents,1):
        text += f'    C: "OO",{model(i)},{model(parent)}\n'
    text += f'    C: "OO",98765,{model(names.index("Body")+1)}\n}}\n'
    path.write_text(text.replace("Count: 4", f"Count: {len(names)}"), encoding="utf-8")

root = Path(sys.argv[1])
base = ["Rig", "Arm", "Tip", "Body"]
for asset, names, parents, offset in [
    ("Sample", base, [0,1,2,1], 0),
    ("Clone", base, [0,1,2,1], 0),
    ("Number", base, [0,1,2,1], 500),
    ("Rename", ["Rig","Hand","Tip","Body"], [0,1,2,1], 0),
    ("Move", base, [0,1,1,1], 0),
    ("Many", base + ["Tip"], [0,1,2,1,1], 0),
    ("MultiRoot", base, [0,1,2,0], 0),
    ("Siblings", base + ["Arm"], [0,1,2,1,1], 0),
    ("Unicode", ["Rig","左 腕","先端","Body"], [0,1,2,1], 0),
]:
    write(root / (asset + ".fbx"), names, parents, offset)
