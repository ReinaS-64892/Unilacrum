"""Generate an original T-pose hierarchy in centimetres."""
import math
from pathlib import Path
import sys

assets = Path(sys.argv[1])
bones = [
    ("Hips", "Rig", 0, 95, 0),
    ("Spine", "Hips", 0, 18, 0),
    ("Chest", "Spine", 0, 20, 0),
    ("Neck", "Chest", 0, 20, 0),
    ("Head", "Neck", 0, 12, 0),
]
for side, x in [("Left", 1), ("Right", -1)]:
    bones.extend([
        (side+"UpperLeg", "Hips", x*10, -5, 0),
        (side+"LowerLeg", side+"UpperLeg", 0, -42, 2),
        (side+"Foot", side+"LowerLeg", 0, -40, -2),
        (side+"Toes", side+"Foot", 0, -5, 15),
        (side+"Shoulder", "Chest", x*6, 15, 0),
        (side+"UpperArm", side+"Shoulder", x*13, 0, 0),
        (side+"LowerArm", side+"UpperArm", x*29, 0, 0),
        (side+"Hand", side+"LowerArm", x*26, 0, 0),
    ])
sample = (assets / "Sample.fbx").read_text()
text = sample.split("Definitions:")[0]
mesh = sample[sample.index("    Geometry:"):sample.index("    Model: 1,")]
text += f'''Definitions:  {{
    Version: 100
    Count: {4+2*len(bones)}
    ObjectType: "Geometry" {{
        Count: 1
    }}
    ObjectType: "GlobalSettings" {{
        Count: 1
    }}
    ObjectType: "Model" {{
        Count: {2+len(bones)}
    }}
    ObjectType: "NodeAttribute" {{
        Count: {len(bones)}
    }}
}}
Objects:  {{
{mesh}    Model: 50, "Model::Body", "Mesh" {{
        Version: 232
    }}
    Model: 1, "Model::Rig", "Null" {{
        Version: 232
    }}
'''
ids = {"Rig": 1}
links = '    C: "OO",1,0\n    C: "OO",50,1\n    C: "OO",98765,50\n'
for i, (name, parent, x, y, z) in enumerate(bones, 2):
    ids[name] = i
    text += f'''    Model: {i}, "Model::{name}", "Null" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Translation", "Lcl Translation", "", "A",{x},{y},{z}
        }}
    }}
    NodeAttribute: {100+i}, "NodeAttribute::{name}", "Null" {{
        TypeFlags: "Null"
    }}
'''
    links += f'    C: "OO",{i},{ids[parent]}\n    C: "OO",{100+i},{i}\n'
(assets / "Human.fbx").write_text(text + "}\nConnections:  {\n" + links + "}\n")
(assets / "Human.fbx.meta").write_text("""fileFormatVersion: 2
guid: aa1206b410664937ae11077735999fff
ModelImporter:
  serializedVersion: 22200
  animationType: 3
  avatarSetup: 1
""")

(assets / "AutoHuman.fbx").write_bytes((assets / "Human.fbx").read_bytes())
(assets / "AutoHuman.fbx.meta").write_text(
    (assets / "Human.fbx.meta").read_text().replace("aa1206b4", "bb1206b4"))

with (assets / "Human.fbx.meta").open("a") as meta:
    meta.write("""  humanDescription:
    serializedVersion: 3
    human:
""")
    for name, *_ in bones:
        meta.write(f"""    - boneName: {name}
      humanName: {name}
      limit:
        min: {{x: -25, y: -30, z: -15}}
        max: {{x: 25, y: 30, z: 15}}
        value: {{x: 0, y: 0, z: 0}}
        length: 0
        modified: {int(name == 'Neck')}
""")
    meta.write("    skeleton:\n")
    for name, parent, x, y, z in [("Human", "", 0, 0, 0), ("Body", "Human", 0, 0, 0), *bones]:
        root = name == "Human"
        meta.write(f"""    - name: {name}
      parentName: {'Human' if parent == 'Rig' else parent}
      position: {{x: {-x/100}, y: {y/100}, z: {z/100}}}
      rotation: {{x: 0, y: 0, z: {int(root)}, w: {int(not root)}}}
      scale: {{x: 1, y: 1, z: 1}}
""")
    meta.write("""    armTwist: 0.34
    foreArmTwist: 0.41
    upperLegTwist: 0.47
    legTwist: 0.55
    armStretch: 0.07
    legStretch: 0.08
    feetSpacing: 0.02
    globalScale: 1
    hasTranslationDoF: 1
    skeletonHasParents: 1
""")

# Change both the original hip height and the leg proportions independently.
(assets / "TallHuman.fbx").write_text(
    (assets / "AutoHuman.fbx").read_text()
    .replace(",0,95,0", ",0,119,0")
    .replace(",0,-42,2", ",0,-53,2")
    .replace(",0,-5,15", ",0,-7,15")
    .replace("10,-5,0", "10,-8,0"))
(assets / "TallHuman.fbx.meta").write_text(
    (assets / "AutoHuman.fbx.meta").read_text().replace("bb1206b4", "cc1206b4"))

for model, prefix, guid in [("PrefixHuman", "Character:", "dd1206b4"),
                            ("SideHuman", "", "ee1206b4"),
                            ("NestedHuman", "DEF_", "ff1206b4")]:
    variant = (assets / "AutoHuman.fbx").read_text()
    for name, *_ in bones:
        label = prefix + name
        if model == "SideHuman":
            for side in ("Left", "Right"):
                if name.startswith(side):
                    label = name[len(side):] + "." + side[0]
        variant = variant.replace(f'::{name}"', f'::{label}"')
    if model == "NestedHuman":
        variant = (variant.replace("Count: 46", "Count: 47").replace("Count: 23", "Count: 24")
                   .replace('    Model: 2,', '''    Model: 80, "Model::Armature", "Null" {
        Version: 232
        Properties70:  {
            P: "Lcl Translation", "Lcl Translation", "", "A",20,12,10
        }
    }
    Model: 2,''')
                   .replace('C: "OO",2,1', 'C: "OO",2,80\n    C: "OO",80,1'))
    (assets / f"{model}.fbx").write_text(variant)
    (assets / f"{model}.fbx.meta").write_text(
        (assets / "AutoHuman.fbx.meta").read_text().replace("bb1206b4", guid))

(assets / "ScaledHuman.fbx").write_text(
    (assets / "NestedHuman.fbx").read_text().replace('"A",20,12,10', '''"A",20,12,10
            P: "RotationActive", "bool", "", "",1
            P: "Lcl Rotation", "Lcl Rotation", "", "A",0,0,30
            P: "Lcl Scaling", "Lcl Scaling", "", "A",2,2,2'''))
(assets / "ScaledHuman.fbx.meta").write_text(
    (assets / "NestedHuman.fbx.meta").read_text().replace("ff1206b4", "af1206b4"))

# Encode an A-pose both as joint rotations and as sloping bone offsets.
for i, model in enumerate(("AposeHuman", "OffsetHuman", "BentHuman", "MildHuman")):
    variant = (assets / "AutoHuman.fbx").read_text()
    for x in (1, -1):
        if model == "OffsetHuman":
            angle = math.radians(45)
            for length in (29, 26):
                variant = variant.replace(f'"A",{x*length},0,0',
                                          f'"A",{x*length*math.cos(angle)},{-length*math.sin(angle)},0')
        else:
            upper = 4 if model == "MildHuman" else 35
            angles = [(13, 0, -x*upper)]
            if model == "BentHuman":
                angles += [(29, -x*25, x*12)]
            for position, y, z in angles:
                key = f'"A",{x*position},0,0'
                variant = variant.replace(key, key + f'''
            P: "RotationActive", "bool", "", "",1
            P: "Lcl Rotation", "Lcl Rotation", "", "A",0,{y},{z}''')
    (assets / f"{model}.fbx").write_text(variant)
    (assets / f"{model}.fbx.meta").write_text(
        (assets / "AutoHuman.fbx.meta").read_text().replace("bb1206b4", f"bf1206b{i}"))
