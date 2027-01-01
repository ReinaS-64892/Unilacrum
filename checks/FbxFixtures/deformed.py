# SPDX-License-Identifier: AGPL-3.0-or-later
"""Add a two-bone skin and one sparse blend shape to the synthetic Sample FBX."""
from pathlib import Path
import sys


def matrix(y):
    return f"1,0,0,0,0,1,0,0,0,0,1,0,0,{y},0,1"


def cluster(object_id, name, bone_y, indices, weights):
    return f'''    Deformer: {object_id}, "SubDeformer::{name}", "Cluster" {{
        Version: 100
        UserData: "", ""
        Indexes: *{len(indices.split(","))} {{
            a: {indices}
        }}
        Weights: *{len(weights.split(","))} {{
            a: {weights}
        }}
        Transform: *16 {{
            a: {matrix(500)}
        }}
        TransformLink: *16 {{
            a: {matrix(bone_y)}
        }}
        Mode: "Normalize"
    }}
'''


def pose_node(node_id, y):
    return f'''        PoseNode:  {{
            Node: {node_id}
            Matrix: *16 {{
                a: {matrix(y)}
            }}
        }}
'''


def replace_once(text, old, new):
    if text.count(old) != 1:
        raise ValueError(f"Expected one occurrence of {old!r} in the synthetic Sample FBX")
    return text.replace(old, new, 1)


source, output = map(Path, sys.argv[1:3])
flex = sys.argv[3] if len(sys.argv) > 3 else None
frame_weights = {"Inbetween": "50,100", "EqualWeights": "100,100", "ReverseWeights": "100,50"}.get(flex)
if frame_weights:
    flex = "Inbetween"
text = source.read_text(encoding="utf-8")
definitions_start = text.index("Definitions:  {")
objects_start = text.index("Objects:  {", definitions_start)
text = text[:definitions_start] + '''Definitions:  {
    Version: 100
    Count: 15
    ObjectType: "GlobalSettings" {
        Count: 1
    }
    ObjectType: "Geometry" {
        Count: 2
    }
    ObjectType: "Model" {
        Count: 4
    }
    ObjectType: "NodeAttribute" {
        Count: 2
    }
    ObjectType: "Deformer" {
        Count: 5
    }
    ObjectType: "Pose" {
        Count: 1
    }
}
''' + text[objects_start:]

for bone_id, name in [(2, "Arm"), (3, "Tip")]:
    text = replace_once(text, f'Model: {bone_id}, "Model::{name}", "Null"',
                        f'Model: {bone_id}, "Model::{name}", "LimbNode"')

objects = '''    NodeAttribute: 901, "NodeAttribute::Arm", "LimbNode" {
        TypeFlags: "Skeleton"
    }
    NodeAttribute: 902, "NodeAttribute::Tip", "LimbNode" {
        TypeFlags: "Skeleton"
    }
    Deformer: 910, "Deformer::Body", "Skin" {
        Version: 101
        Link_DeformAcuracy: 50
        SkinningType: "Linear"
    }
'''
# Sample's local translations are Rig=100, Arm=200, Tip=300, Body=400 along Y.
# Arm and Body are children of Rig, and Tip is a child of Arm.
motions = {"Inbetween": 3, "LaterSplit": 3, "EarlySplit": 10, "ShapeInside": 4.804, "ShapeOutside": 4.805, "Converge": 6, "Diverge": 3}
split = flex == "Split" or flex in motions
duplicates = ("Joined", "Filtered", "DifferentSkin", "DifferentShape")
if flex in ("Filtered", "DifferentSkin"):
    weight = "0.00001" if flex == "Filtered" else "0.1"
    objects += cluster(911, "Arm", 300, "0,1,4", f"1,0.5,{weight}")
elif flex != "Weights":
    objects += cluster(911, "Arm", 300, "0,1", "1,0.5")
if flex == "Weights":
    # Six influences, one tiny secondary weight, and an unweighted point.
    objects += cluster(911, "Arm", 300, "0,1", "0.2,0.9995")
    objects += cluster(912, "Tip", 600, "0,1", "0.05,0.0005")
    for i, weight in enumerate(["0.4", "0.1", "0.22", "0.03"]):
        objects += f'    Model: {10+i}, "Model::Joint{i}", "LimbNode" {{\n        Version: 232\n    }}\n'
        objects += f'    NodeAttribute: {950+i}, "NodeAttribute::Joint{i}", "LimbNode" {{\n        TypeFlags: "Skeleton"\n    }}\n'
        objects += cluster(913+i, f"Joint{i}", 300, "0", weight)
elif split or flex in duplicates:
    objects += cluster(912, "Tip", 600, "1,2,3,4", "0.5,1,1,1")
elif flex:
    objects += cluster(912, "Tip", 600, "1,2,3", "0.5,1,1")
else:
    objects += cluster(912, "Tip", 600, "1,2", "0.5,1")
objects += '''    Pose: 920, "Pose::BindPose", "BindPose" {
        Type: "BindPose"
        Version: 100
        NbPoseNodes: 4
'''
for node_id, y in [(1, 100), (2, 300), (3, 600), (4, 500)]:
    objects += pose_node(node_id, y)
if flex == "Weights":
    objects = objects.replace("NbPoseNodes: 4", "NbPoseNodes: 8")
    objects += "".join(pose_node(10+i, 300) for i in range(4))
objects += '''    }
    Geometry: 930, "Geometry::Raise", "Shape" {
        Version: 100
        Indexes: *1 {
            a: 2
        }
        Vertices: *3 {
            a: 0,0,50
        }
        Normals: *3 {
            a: 0,0,0
        }
    }
    Deformer: 931, "Deformer::BodyShapes", "BlendShape" {
        Version: 100
    }
    Deformer: 932, "SubDeformer::Raise", "BlendShapeChannel" {
        Version: 100
        DeformPercent: 0
        FullWeights: *1 {
            a: 100
        }
    }
'''
text = replace_once(text, "}\nConnections:  {\n", objects + "}\nConnections:  {\n" + '''    C: "OO",901,2
    C: "OO",902,3
    C: "OO",910,98765
    C: "OO",911,910
    C: "OO",912,910
    C: "OO",2,911
    C: "OO",3,912
    C: "OO",931,98765
    C: "OO",932,931
    C: "OO",930,932
''')
if flex == "Weights":
    for kind, old in [("Model", 4), ("NodeAttribute", 2), ("Deformer", 5)]:
        prefix = f'ObjectType: "{kind}" {{\n        Count: '
        text = replace_once(text, prefix + str(old), prefix + str(old + 4))
    text = replace_once(text, "Count: 15", "Count: 27")
    links = ""
    for i in range(4):
        links += f'    C: "OO",{950+i},{10+i}\n    C: "OO",{10+i},2\n    C: "OO",{10+i},{913+i}\n    C: "OO",{913+i},910\n'
    text = replace_once(text, "Connections:  {\n", "Connections:  {\n" + links)
elif flex:
    if flex != "DifferentShape":
        text = replace_once(text, "a: 2\n", "a: 1\n")
    if flex in duplicates:
        # The second face uses a distinct control point coinciding with point 2.
        text = replace_once(text, "Vertices: *12", "Vertices: *15")
        text = replace_once(text, "0,100,0,100,100,0", "0,100,0,100,100,0,0,100,0")
        text = replace_once(text, "0,1,-3,2,1,-4", "0,1,-3,4,1,-4")
    if split or flex in ("Slide", "Authored") or flex in duplicates:
        text = replace_once(text, "a: 0,0,50\n", "a: 0,50,0\n")
    if flex in ("Tiny", "Above"):
        x = "0.000001" if flex == "Tiny" else "0.00000101"
        text = replace_once(text, "a: 0,0,0\n", f"a: {x},0.000001,0\n")
    if flex == "Missing":
        text = replace_once(text, "        Normals: *3 {\n            a: 0,0,0\n        }\n", "")
    if flex == "Authored":
        text = replace_once(text, ",".join(["0,0,1"] * 6), ",".join(["0.6,0,0.8"] * 6))
        text = replace_once(text, "a: 0,0,0\n", "a: 0.6,0,-0.2\n")
    if split:
        if flex != "Split":
            distance = motions[flex]
            text = replace_once(text, "a: 0,50,0\n", f"a: 0,{distance},0\n")
        # Two faces share only their origin. Only one tangent rotates in the shape.
        text = replace_once(text, "Vertices: *12", "Vertices: *15")
        text = replace_once(text, "0,100,0,100,100,0", "0,100,0,-100,0,0,0,-100,0")
        if flex in ("Converge", "Diverge"):
            y = -3 if flex == "Converge" else 3
            text = replace_once(text, "-100,0,0,0,-100", f"-100,{y},0,0,-100")
        text = replace_once(text, "0,1,-3,2,1,-4", "0,1,-3,0,3,-5")
        text = replace_once(text, "1,1,0.25,1", "-1,0,0,-1")
        text = replace_once(text, "0,1,2,2,1,3", "0,1,2,0,3,4")
if flex in ("LaterSplit", "EarlySplit", "NormalSplit", "Inbetween"):
    # One shape keeps a shared vertex, the other separates its two corners.
    # Swap their order to check whether an earlier frame loses the second delta.
    if flex == "NormalSplit":
        text = replace_once(text, "a: 0,0,50\n", "a: 0,0,1\n")
        move = "0,0,30"
    else:
        move = "0,10,0" if flex in ("LaterSplit", "Inbetween") else "0,3,0"
    geo = text[text.index("    Geometry: 930"):text.index("    Deformer: 931")]
    geo = geo.replace("930,", "940,").replace("Raise", "Bend")
    old = "0,0,1" if flex == "NormalSplit" else f"0,{motions[flex]},0"
    geo = replace_once(geo, f"a: {old}\n", f"a: {move}\n")
    text = replace_once(text, 'ObjectType: "Geometry" {\n        Count: 2', 'ObjectType: "Geometry" {\n        Count: 3')
    if flex == "Inbetween":
        # Both geometries belong to a single progressive blend shape.
        text = replace_once(text, "}\nConnections:", geo + "}\nConnections:")
        text = replace_once(text, '    C: "OO",930,932', '    C: "OO",930,932\n    C: "OO",940,932')
        text = replace_once(text, "FullWeights: *1 {\n            a: 100", "FullWeights: *2 {\n            a: " + frame_weights)
        text = replace_once(text, "Count: 15", "Count: 16")
    else:
        channel = text[text.index("    Deformer: 932"):text.index("}\nConnections:")]
        channel = channel.replace("932,", "942,").replace("Raise", "Bend")
        text = replace_once(text, "}\nConnections:", geo + channel + "}\nConnections:")
        text = replace_once(text, '    C: "OO",930,932', '    C: "OO",930,932\n    C: "OO",942,931\n    C: "OO",940,942')
        text = replace_once(text, "Count: 15", "Count: 17")
        text = replace_once(text, "Count: 5", "Count: 6")
if flex and flex.startswith("Quad"):
    text = replace_once(text, "Indexes: *1 {\n            a: 1", f"Indexes: *1 {{\n            a: {int(flex[-1])}")
output.write_text(text, encoding="utf-8")
