# SPDX-License-Identifier: AGPL-3.0-or-later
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


def hierarchy(bones):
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
{mesh}    Model: 90, "Model::Body", "Mesh" {{
        Version: 232
    }}
    Model: 1, "Model::Rig", "Null" {{
        Version: 232
    }}
'''
    ids = {"Rig": 1}
    links = '    C: "OO",1,0\n    C: "OO",90,1\n    C: "OO",98765,90\n'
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
    return text + "}\nConnections:  {\n" + links + "}\n"


(assets / "Human.fbx").write_text(hierarchy(bones))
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

# Reverse the fingers so traversal order cannot stand in for their anatomy.
for i, model in enumerate(("FingerHuman", "JointHuman", "PartialHuman", "CurlHuman")):
    joints = []
    for side, x in (("Left", 1), ("Right", -1)):
        if model == "PartialHuman" and side == "Right":
            continue
        for digit, z in (("Little", -3), ("Ring", -1), ("Middle", 1), ("Index", 3), ("Thumb", 4)):
            parent = side + "Hand"
            for j, segment in enumerate(("Proximal", "Intermediate", "Distal", "End")):
                name = side + digit + segment
                if model == "JointHuman":
                    name = f"Joint{len(joints)}"
                if model == "PartialHuman":
                    if j == 2:
                        break
                    name = side + "Hand" + digit + str(j+1)
                distance = (3, 2, 2, 1)[j] if digit == "Thumb" else (8, 3, 2, 1)[j]
                depth = z if not j else (2 if digit == "Thumb" else 0)
                joints.append((name, parent, x*distance, 0, depth))
                parent = name
    if model in ("PartialHuman", "FingerHuman"):
        joints.append(("Sword", "LeftHand", 0, 0, 0))
    variant = hierarchy(bones + joints)
    if model == "CurlHuman":
        for name, _, x, y, z in joints:
            start = variant.index(f'"Model::{name}"')
            offset = variant.index("\n", variant.index('P: "Lcl Translation"', start))
            rotation = -25 if x > 0 else 25
            variant = (variant[:offset] +
                       f'\n            P: "Lcl Rotation", "Lcl Rotation", "", "A",0,0,{rotation}' +
                       variant[offset:])
    (assets / f"{model}.fbx").write_text(variant)
    (assets / f"{model}.fbx.meta").write_text(
        (assets / "AutoHuman.fbx.meta").read_text().replace("bb1206b4", f"cf1206b{i}"))

# The shoulder attachment, rather than the bone name, determines how much
# of the centre line can drive both arms.
for i, (model, labels, heights) in enumerate([
    ("SingleSpine", ["Back"], [38]),
    ("ShortChest", ["Spine", "Chest"], [24, 14]),
    ("UpperTorso", ["Spine", "Chest", "UpperChest"], [14, 12, 12]),
    ("NumberedTorso", ["Back1", "Back2", "Back3"], [14, 12, 12]),
    ("LowShoulders", ["Spine", "Chest", "UpperChest"], [14, 12, 12]),
    *((f"Torso{count}", [f"Back{j+1}" for j in range(count)], [38/count]*count)
      for count in range(4, 12)),
]):
    chain = [bones[0]]
    for label, height in zip(labels, heights):
        chain.append((label, chain[-1][0], 0, height, 0))
    for name, parent, x, y, z in bones[3:]:
        if parent == "Chest":
            parent = labels[-1]
            if model == "LowShoulders" and name.endswith("Shoulder"):
                parent = labels[-2]
                y += heights[-1]
        chain.append((name, parent, x, y, z))
    (assets / f"{model}.fbx").write_text(hierarchy(chain))
    (assets / f"{model}.fbx.meta").write_text(
        (assets / "AutoHuman.fbx.meta").read_text().replace("bb1206b4", f"df1206b{i:x}"))

# Use a different root name from the source. The copied pose still names Human.
(assets / "SourceSnapshot.fbx").write_bytes((assets / "Human.fbx").read_bytes())
source = (assets / "Human.fbx.meta").read_text()
(assets / "SourceSnapshot.fbx.meta").write_text(
    source.replace("aa1206b4", "ef1206b0").replace("avatarSetup: 1", "avatarSetup: 2") +
    "  lastHumanDescriptionAvatarSource: {fileID: 9000000, guid: aa1206b410664937ae11077735999fff, type: 3}\n")
