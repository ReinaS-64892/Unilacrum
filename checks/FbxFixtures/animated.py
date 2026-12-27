# SPDX-License-Identifier: AGPL-3.0-or-later
"""Add a one-second animation to the synthetic Deformed FBX in the given directory."""
from pathlib import Path
import sys


FBX_SECOND = 46186158000


def replace_once(text, old, new):
    if text.count(old) != 1:
        raise ValueError(f"Expected one occurrence of {old!r} in the synthetic FBX")
    return text.replace(old, new, 1)


def curve_node(object_id, name, defaults):
    properties = "".join(f'            P: "d|{channel}", "Number", "", "A",{value}\n'
                         for channel, value in defaults.items())
    return f'''    AnimationCurveNode: {object_id}, "AnimCurveNode::{name}", "" {{
        Properties70:  {{
{properties}        }}
    }}
'''


def linear_curve(object_id, first, last):
    return f'''    AnimationCurve: {object_id}, "AnimCurve::", "" {{
        Default: {first}
        KeyVer: 4008
        KeyTime: *2 {{
            a: 0,{FBX_SECOND}
        }}
        KeyValueFloat: *2 {{
            a: {first},{last}
        }}
        KeyAttrFlags: *1 {{
            a: 4
        }}
        KeyAttrDataFloat: *4 {{
            a: 0,0,0,0
        }}
        KeyAttrRefCount: *1 {{
            a: 2
        }}
    }}
'''


directory = Path(sys.argv[1])


def animate(text, objects_before, channels):
    unit = '        P: "UnitScaleFactor", "double", "Number", "",1\n'
    text = replace_once(text, unit, unit + f'''        P: "TimeMode", "enum", "", "",6
        P: "TimeSpanStart", "KTime", "Time", "",0
        P: "TimeSpanStop", "KTime", "Time", "",{FBX_SECOND}
''')
    text = replace_once(text, f"    Count: {objects_before}\n", f"    Count: {objects_before + 2 + 2 * len(channels)}\n")
    text = replace_once(text, "}\nObjects:  {\n", '''    ObjectType: "AnimationStack" {
        Count: 1
    }
    ObjectType: "AnimationLayer" {
        Count: 1
    }
    ObjectType: "AnimationCurveNode" {
        Count: 4
    }
    ObjectType: "AnimationCurve" {
        Count: 4
    }
}
Objects:  {
'''.replace('Count: 4', f'Count: {len(channels)}'))
    objects = f'''    AnimationStack: 940, "AnimStack::Motion", "" {{
        Properties70:  {{
            P: "LocalStart", "KTime", "Time", "",0
            P: "LocalStop", "KTime", "Time", "",{FBX_SECOND}
            P: "ReferenceStart", "KTime", "Time", "",0
            P: "ReferenceStop", "KTime", "Time", "",{FBX_SECOND}
        }}
    }}
    AnimationLayer: 941, "AnimLayer::BaseLayer", "" {{
    }}
'''
    connections = '    C: "OO",941,940\n'
    for index, (name, defaults, channel, endpoint, target_id, target_property) in enumerate(channels):
        node_id = 942 + 2 * index
        curve_id = node_id + 1
        objects += curve_node(node_id, name, defaults) + linear_curve(curve_id, defaults[channel], endpoint)
        connections += f'''    C: "OO",{node_id},941
    C: "OP",{node_id},{target_id},"{target_property}"
    C: "OP",{curve_id},{node_id},"d|{channel}"
'''
    text = replace_once(text, "}\nConnections:  {\n", objects + "}\nConnections:  {\n" + connections)
    text += f'''Takes:  {{
    Current: "Motion"
    Take: "Motion" {{
        FileName: "Motion.tak"
        LocalTime: 0,{FBX_SECOND}
        ReferenceTime: 0,{FBX_SECOND}
    }}
}}
'''
    return text


text = (directory / "Deformed.fbx").read_text(encoding="utf-8")
channels = [
    ("T", {"X": 0, "Y": 200, "Z": 0}, "X", 100, 2, "Lcl Translation"),
    ("R", {"X": 0, "Y": 0, "Z": 0}, "Z", 30, 2, "Lcl Rotation"),
    ("S", {"X": 1, "Y": 1, "Z": 1}, "Y", 2, 2, "Lcl Scaling"),
    ("DeformPercent", {"DeformPercent": 0}, "DeformPercent", 100, 932, "DeformPercent"),
]
text = animate(text, 15, channels)
(directory / "Animated.fbx").write_text(text, encoding="utf-8")

# An unkeyed node is not a track. Equal-valued keys still define a clip.
empty = "".join(line for line in text.splitlines(keepends=True) if ',"d|' not in line)
(directory / "EmptyTake.fbx").write_text(empty)
constant = text
for _, defaults, channel, endpoint, _, _ in channels:
    pair = f"a: {defaults[channel]},{endpoint}\n        }}\n        KeyAttrFlags"
    constant = constant.replace(pair, f"a: {defaults[channel]},{defaults[channel]}\n        }}\n        KeyAttrFlags")
(directory / "Constant.fbx").write_text(constant)

# Place the source take at seconds 1..2. The clip frame numbers are absolute.
shifted = text.replace(f"0,{FBX_SECOND}", f"{FBX_SECOND},{2*FBX_SECOND}")
shifted = shifted.replace(f'"KTime", "Time", "",{FBX_SECOND}\n', f'"KTime", "Time", "",{2*FBX_SECOND}\n')
shifted = shifted.replace('"KTime", "Time", "",0\n', f'"KTime", "Time", "",{FBX_SECOND}\n')
(directory / "Split.fbx").write_text(shifted)
(directory / "Split.fbx.meta").write_text("""fileFormatVersion: 2
guid: 1234567890abcdef1234567890abcdef
ModelImporter:
  serializedVersion: 22200
  animations:
    clipAnimations:
    - serializedVersion: 16
      name: Early
      takeName: Motion
      firstFrame: 25
      lastFrame: 42
      loopTime: 1
    - serializedVersion: 16
      name: Late
      takeName: Motion
      firstFrame: 48
      lastFrame: 65
      loopTime: 0
    - serializedVersion: 16
      name: Still
      takeName: Motion
      firstFrame: 42
      lastFrame: 42
      loopTime: 0
    - serializedVersion: 16
      name: Outside
      takeName: Motion
      firstFrame: 65
      lastFrame: 70
      loopTime: 0
  importAnimation: 1
  animationType: 2
""")


def blink(name, first, last, parent=False, inherit=True, mixed=False, middle=None):
    curve = linear_curve(949, first, last)
    if middle is not None:
        curve = (curve.replace("*2", "*3")
                 .replace(f"0,{FBX_SECOND}", f"0,{FBX_SECOND//2},{FBX_SECOND}")
                 .replace(f"a: {first},{last}\n", f"a: {first},{middle},{last}\n")
                 .replace("a: 2\n", "a: 3\n"))
    body = '0,400,0\n'
    props = '            P: "Visibility", "Visibility", "", "A",1\n'
    if not inherit:
        props += '            P: "Visibility Inheritance", "Visibility Inheritance", "", "",0\n'
    data = replace_once(text, body, body + props)
    data = replace_once(data, curve_node(948, "DeformPercent", {"DeformPercent": 0}) + linear_curve(949, 0, 100),
                        curve_node(948, "Visibility", {"Visibility": 1}) + curve)
    data = replace_once(data, '948,932,"DeformPercent"', f'948,{1 if parent else 4},"Visibility"')
    data = replace_once(data, '949,948,"d|DeformPercent"', '949,948,"d|Visibility"')
    if not mixed:
        data = "".join(line for line in data.splitlines(keepends=True)
                       if ',"d|' not in line or ',"d|Visibility"' in line)
        for deformer in (910, 931):
            data = replace_once(data, f'    C: "OO",{deformer},98765\n', '')
    (directory / f"{name}.fbx").write_text(data)


blink("BlinkThree", 1, 1, middle=0)
blink("BlinkRise", 0, 1)
blink("BlinkFraction", 0.01, 0.4)
blink("BlinkDark", 0, 0)
blink("BlinkSkin", 1, 0, mixed=True)
blink("BlinkParent", 1, 0, parent=True)
blink("BlinkIndependent", 1, 0, parent=True, inherit=False)
blink("BlinkIgnored", 1, 0)
(directory / "BlinkIgnored.fbx.meta").write_text("""fileFormatVersion: 2
guid: 49fb19385ef1478c85bc14c065e0acdd
ModelImporter:
  serializedVersion: 22200
  meshes:
    importVisibility: 0
""")


def component_clip(source, output, channels):
    base = (directory / f"{source}.fbx").read_text()
    (directory / f"{output}.fbx").write_text(animate(base, 18, channels))


def scalar(name, start, end, target):
    return name, {name: start}, name, end, target, name


component_clip("Lamp", "MotionLamp", [
    scalar("Intensity", 175, 300, 202),
    ("Color", {"X": .25, "Y": .5, "Z": .75}, "X", 1, 202, "Color"),
    scalar("OuterAngle", 48, 80, 202),
    scalar("FarAttenuationEnd", 350, 500, 202),
])
component_clip("Cam", "MotionCam", [
    scalar("FocalLength", 60, 30, 200),
    scalar("FocusDistance", 321, 500, 200),
    scalar("FilmOffsetX", .15, .3, 200),
    scalar("NearPlane", 23, 43, 200),
])
component_clip("Cam", "MotionSensor", [
    scalar("FilmWidth", 1.5, 2, 200),
    scalar("FilmHeight", .8, 1.2, 200),
    scalar("FilmOffsetY", .04, .2, 200),
    scalar("FarPlane", 34567, 55555, 200),
])


component_clip("Lamp", "MotionColors", [
    ("Color", {"X": .25, "Y": .5, "Z": .75}, "Y", .1, 202, "Color"),
    ("Color", {"X": .25, "Y": .5, "Z": .75}, "Z", .3, 201, "Color"),
    scalar("Intensity", 175, 100, 201),
    scalar("Intensity", 175, 50, 202),
])

# The same lenses with default, disabled, and tighter curve reduction.
for index, (asset, compression, error) in enumerate([
    ("Projection", 1, .5), ("ProjectionRaw", 0, .5), ("ProjectionFine", 1, .1)
]):
    component_clip("Cam", asset, [
        scalar("FocalLength", 60, 30, 200),
        scalar("FieldOfView", 55, 80, 201),
        scalar("FieldOfView", 55, 80, 202),
        scalar("FieldOfViewY", 38, 58, 203),
    ])
    (directory / f"{asset}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: f0fe80715f2548efbd057fa37387a91{index}
ModelImporter:
  serializedVersion: 22200
  meshes:
    importPhysicalCameras: 0
  animations:
    animationCompression: {compression}
    animationPositionError: {error}
""")

# Animated model root in Z-up coordinates with a skinned, morphing child.
z_up = replace_once(text, '"UpAxis", "int", "Integer", "",1', '"UpAxis", "int", "Integer", "",2')
z_up = replace_once(z_up, '"FrontAxis", "int", "Integer", "",2', '"FrontAxis", "int", "Integer", "",1')
for curve in (942, 944, 946):
    z_up = replace_once(z_up, f'"OP",{curve},2,', f'"OP",{curve},1,')
z_up = replace_once(z_up, '943,942,"d|X"', '943,942,"d|Z"')
z_up = replace_once(z_up, 'P: "d|Y", "Number", "", "A",200', 'P: "d|Y", "Number", "", "A",100')
(directory / "ZMotion.fbx").write_text(z_up)

# Normalized clip events on a shifted take, including ties and times outside the slice.
events = "      events:\n"
for i, time in enumerate((0.8, 0, 0.25, 0.25, 1, 1.2, -0.1)):
    reference = ("{fileID: 9000000, guid: aa1206b410664937ae11077735999fff, type: 3}"
                 if i == 2 else "{instanceID: 0}")
    events += f"""      - time: {time}
        functionName: Signal{i}
        data: "marker: {i}"
        objectReferenceParameter: {reference}
        floatParameter: {i * -0.5}
        intParameter: {i - 4}
        messageOptions: {i % 2}
"""
(directory / "Signals.fbx").write_bytes((directory / "Split.fbx").read_bytes())
meta = (directory / "Split.fbx.meta").read_text().replace(
    "1234567890abcdef1234567890abcdef", "bcde123490abcdef1234567890abcdef")
(directory / "Signals.fbx.meta").write_text(meta.replace("      loopTime:", events + "      loopTime:"))
(directory / "NoKeys.fbx").write_bytes((directory / "EmptyTake.fbx").read_bytes())
(directory / "NoKeys.fbx.meta").write_text(
    (directory / "Signals.fbx.meta").read_text().replace("bcde1234", "afcd1234"))

# Compare path selection independently of BlendShape animation.
animated = (directory / "Animated.fbx").read_text()
# CopyFromOther uses the clip's saved paths even when the source mask differs.
mask_guid = "678659fa49fd46dba374ccd11a3e0001"
(directory / "Source.mask").write_text(f"""%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!319 &31900000
AvatarMask:
  m_Name: Source
  m_Mask: {"01000000" * 13}
  m_Elements:
  - m_Path: Arm
    m_Weight: 1
  - m_Path: Body
    m_Weight: 0
""")
(directory / "Source.mask.meta").write_text(f"""fileFormatVersion: 2
guid: {mask_guid}
NativeFormatImporter:
  mainObjectFileID: 31900000
""")
body_mask = "01000000" * 5 + "00000000" + "01000000" * 7
for asset, guid, data in [
    ("CopiedMask", "91de1153542a40e88ebc822093703b39", animated),
    ("Masked", "a74c9f4b2815441485cadc910b1c232a", animated),
    ("MaskOnly", "51c0bf89c94145899d66fd84fbc3f790",
     replace_once(animated, '    C: "OP",949,948,"d|DeformPercent"', '')),
]:
    (directory / f"{asset}.fbx").write_text(data)
    meta = f"""fileFormatVersion: 2
guid: {guid}
ModelImporter:
  serializedVersion: 22200
  animations:
    clipAnimations:
"""
    for name, paths in [
        ("SkipArm", [("", 1), ("Arm", 0), ("Arm/Tip", 1), ("Body", 1)]),
        ("SkipBody", [("", 1), ("Arm", 1), ("Body", 0)]),
        ("Fraction", [("Arm", 0.001)]),
        ("Case", [("arm", 1)]),
        ("NoPaths", []),
    ]:
        marker = "      events:\n      - time: 0.5\n        functionName: Marker\n" if name == "Case" else ""
        meta += f"""    - serializedVersion: 16
      name: {name}
{marker}      takeName: Motion
      firstFrame: 0
      lastFrame: 18
      maskType: {int(asset == "CopiedMask")}
      bodyMask: {body_mask}
      transformMask:"""
        meta += "\n" if paths else " []\n"
        for path, weight in paths:
            meta += f"      - path: {path}\n        weight: {weight}\n"
    if asset == "CopiedMask":
        meta = meta.replace("      bodyMask:", f"      maskSource: {{fileID: 31900000, guid: {mask_guid}, type: 2}}\n      bodyMask:")
    (directory / f"{asset}.fbx.meta").write_text(meta)

(directory / "Parametric.fbx").write_text(animated)
meta = """fileFormatVersion: 2
guid: b53898ca98b540b58424c95087a9da2c
ModelImporter:
  serializedVersion: 22200
  animations:
    clipAnimations:
"""
for name, first, last in [("Interval", 3, 21), ("Point", 12, 12), ("Short", 12, 12.25), ("Overrun", 12, 42)]:
    meta += f"""    - serializedVersion: 16
      name: {name}
      takeName: Motion
      firstFrame: {first}
      lastFrame: {last}
      curves:
"""
    for parameter, slope, mode, pre, post in [("Power", 3, 0, 2, 2), ("Step", "Infinity", 97, 1, 0), ("", -1, 0, 2, 2)]:
        meta += f"""      - name: {parameter}
        curve:
          serializedVersion: 2
          curve:
          - serializedVersion: 3
            time: 0
            value: 2
            inSlope: 1
            outSlope: {slope}
            tangentMode: {mode}
            weightedMode: 0
            inWeight: 0
            outWeight: 0
          - serializedVersion: 3
            time: 0.4
            value: 5
            inSlope: -4
            outSlope: 1
            tangentMode: 0
            weightedMode: 3
            inWeight: 0.2
            outWeight: 0.7
          - serializedVersion: 3
            time: 1
            value: 0
            inSlope: -2
            outSlope: 0
            tangentMode: 0
            weightedMode: 0
            inWeight: 0
            outWeight: 0
          preInfinity: {pre}
          postInfinity: {post}
          rotationOrder: 4
"""
(directory / "Parametric.fbx.meta").write_text(meta)

# Preserve full-rate Animator curves to isolate motion extraction from key reduction.
yaw = replace_once(animated, '945,944,"d|Z"', '945,944,"d|Y"')
lift = replace_once(animated, '943,942,"d|X"', '943,942,"d|Y"')
# Combined pitch, yaw and roll distinguish vertical-axis twist from projected forward.
mixed = replace_once(yaw, '    Count: 25\n', '    Count: 27\n')
mixed = replace_once(mixed, 'ObjectType: "AnimationCurve" {\n        Count: 4',
                     'ObjectType: "AnimationCurve" {\n        Count: 6')
mixed = replace_once(mixed, linear_curve(945, 0, 30),
                     linear_curve(945, 0, 30) + linear_curve(971, 0, 45) + linear_curve(972, 0, 60))
mixed = replace_once(mixed, '    C: "OP",945,944,"d|Y"',
                     '    C: "OP",945,944,"d|Y"\n    C: "OP",971,944,"d|X"\n    C: "OP",972,944,"d|Z"')
for i, (model, data, bone, path, setup) in enumerate([
    ("Travel", animated, "Arm", "Arm/Tip", 1),
    ("Heading", yaw, "Arm", "", 1),
    ("Lift", lift, "Arm", "", 1),
    ("ChildTravel", animated, "Tip", "", 1),
    ("PathTravel", animated, "", "Arm/Tip", 1),
    ("SoloTravel", animated, "", "Arm", 0),
    ("StillTravel", animated, "Body", "", 1),
    ("StartTravel", replace_once(animated, "a: 0,30\n", "a: 20,50\n"), "Arm", "", 1),
    ("DefaultTravel", animated, "Arm", "", 1),
    ("MixedTravel", mixed, "Arm", "", 1),
]):
    (directory / f"{model}.fbx").write_text(data)
    (directory / f"{model}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 490bf38bcc49480796caf77c1b80049{i}
ModelImporter:
  serializedVersion: 22200
  animationType: 2
  avatarSetup: {setup}
  humanDescription:
    rootMotionBoneName: {bone}
  animations:
    motionNodeName: {path}
    animationCompression: {3 if model == "DefaultTravel" else 0}
    clipAnimations:
    - serializedVersion: 16
      name: Whole
      takeName: Motion
      firstFrame: 0
      lastFrame: 30
    - serializedVersion: 16
      name: Middle
      takeName: Motion
      firstFrame: 12
      lastFrame: 24
""")
    if model in ("Heading", "Lift", "Travel", "MixedTravel"):
        with (directory / f"{model}.fbx.meta").open("a") as f:
            for name, flags in [
                ("Baked", {"loopBlendOrientation": 1, "loopBlendPositionY": 1, "loopBlendPositionXZ": 1}),
                ("Offsets", {"orientationOffsetY": 30, "level": 0.25}),
                ("Original", {"keepOriginalPositionY": 0, "keepOriginalPositionXZ": 1,
                              "keepOriginalOrientation": 1, "orientationOffsetY": -15, "level": -0.5}),
                ("FreezeYaw", {"loopBlendOrientation": 1, "orientationOffsetY": 15}),
            ]:
                f.write(f"""    - serializedVersion: 16
      name: {name}
      takeName: Motion
      firstFrame: 12
      lastFrame: 24
""")
                for key, value in flags.items():
                    f.write(f"      {key}: {value}\n")

# Compare raw sampling and PlayableGraph evaluation of the same sliced take.
for i, (model, data, bone) in enumerate([
    ("LoopArm", animated, "Arm"), ("LoopTurn", yaw, "Arm"), ("LoopTilt", mixed, "Arm"),
    ("LoopHeight", lift, "Arm"), ("LoopFree", animated, ""),
    ("LoopLamp", (directory / "MotionLamp.fbx").read_text(), ""), ("LoopPath", animated, "Arm"),
    ("LoopVisible", (directory / "BlinkRise.fbx").read_text(), ""),
]):
    (directory / f"{model}.fbx").write_text(data)
    meta = f"""fileFormatVersion: 2
guid: 74abf38bcc49480796caf77c1b80049{i}
ModelImporter:
  serializedVersion: 22200
  animationType: 2
  avatarSetup: 1
  humanDescription:
    rootMotionBoneName: {bone}
  animations:
    motionNodeName: {"Arm/Tip" if model == "LoopPath" else ""}
    animationCompression: 0
    clipAnimations:
"""
    for name, loop, blend, offset in [
        ("Once", 0, 1, 0.25), ("Wrap", 1, 0, 0), ("Blend", 1, 1, 0),
        ("Shift", 1, 0, 0.25), ("Both", 1, 1, 0.25), ("Negative", 1, 1, -0.25),
    ]:
        meta += f"""    - serializedVersion: 16
      name: {name}
      takeName: Motion
      firstFrame: {0 if model == "LoopVisible" else 6}
      lastFrame: {30 if model == "LoopVisible" else 24}
      loopTime: {loop}
      loopBlend: {blend}
      cycleOffset: {offset}
"""
    (directory / f"{model}.fbx.meta").write_text(meta)

for i, (name, data, origin) in enumerate([
    ("AddPose", animated, 0), ("AddShift", shifted, 30), ("AddMixed", mixed, 0),
    ("AddLamp", (directory / "MotionLamp.fbx").read_text(), 0),
]):
    (directory / f"{name}.fbx").write_text(data)
    meta = f"""fileFormatVersion: 2
guid: fe0438d72f574b498d9cb29163cb124{i}
ModelImporter:
  serializedVersion: 22200
  animationType: 2
  avatarSetup: 1
  animations:
    animationCompression: 0
    clipAnimations:
"""
    for clip, frame in [("Off", 12), ("First", 6), ("Fraction", 10.5), ("Last", 24),
                        ("Before", 3), ("After", 28), ("Early", -3), ("Late", 34), ("Tail", 33)]:
        meta += f"""    - serializedVersion: 16
      name: {clip}
      takeName: Motion
      firstFrame: {origin + 6}
      lastFrame: {origin + (36 if clip == "Tail" else 24)}
      hasAdditiveReferencePose: {int(clip != "Off")}
      additiveReferencePoseFrame: {origin + frame}
"""
    (directory / f"{name}.fbx.meta").write_text(meta)

# Four keyed channels on a mapped human skeleton. The target rig has longer legs.
for i, (model, rotations) in enumerate([
    ("Wave", [(12, "Z", 35), (13, "Y", 40), (6, "Y", 25), (3, "X", 12)]),
    ("Stride", [(7, "X", 26), (8, "X", -40), (15, "X", -12), (4, "Y", 15)]),
    ("OffsetGoals", [(12, "Z", 25), (20, "X", 30), (8, "X", 25), (16, "Z", 12)]),
    ("Reach", [(14, "Z", 25), (22, "X", 30), (9, "X", 25), (17, "Z", 12)]),
    ("Grip", [(35, "Z", -42), (36, "Z", -30), (47, "Y", 13), (61, "Z", 24)]),
]):
    source = {"Reach": "TallHuman", "Grip": "FingerHuman"}.get(model, "AutoHuman")
    rig = (directory / f"{source}.fbx").read_text()
    if model == "OffsetGoals":
        for bone in (9, 14, 17, 22):
            start = rig.index('            P: "Lcl Translation"', rig.index(f'    Model: {bone},'))
            rig = rig[:start] + '            P: "Lcl Rotation", "Lcl Rotation", "", "A",15,30,-50\n' + rig[start:]
    data = animate(rig, 128 if model == "Grip" else 46, [
        ("R", {"X": 0, "Y": 0, "Z": 0}, axis, angle, target, "Lcl Rotation")
        for target, axis, angle in rotations
    ])
    (directory / f"{model}.fbx").write_text(data)
    (directory / f"{model}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 548a97de153e4cff9734d10d1b88716{i}
ModelImporter:
  serializedVersion: 22200
  animationType: 3
  avatarSetup: 1
  animations:
    animationCompression: 0
""")

rig = (directory / "AutoHuman.fbx").read_text()
data = animate(rig, 46, [
    ("T", {"X": 0, "Y": 95, "Z": 0}, "X", 130, 2, "Lcl Translation"),
    ("R", {"X": 0, "Y": 0, "Z": 0}, "Y", 70, 2, "Lcl Rotation"),
])
(directory / "HumanTravel.fbx").write_text(data)
(directory / "HumanTravel.fbx.meta").write_text(
    (directory / "Stride.fbx.meta").read_text().replace("548a97de", "548b97de"))

(directory / "HumanLoop.fbx").write_text(data)
(directory / "HumanLoop.fbx.meta").write_text(
    (directory / "HumanTravel.fbx.meta").read_text().replace("548b97de", "548c97de") + """    clipAnimations:
    - serializedVersion: 16
      name: Loop
      takeName: Motion
      firstFrame: 0
      lastFrame: 30
      loopTime: 1
      loopBlend: 0
      loopBlendOrientation: 0
      keepOriginalOrientation: 1
      events:
      - time: 0.25
        functionName: Step
        data: left
        objectReferenceParameter: {fileID: 9000000, guid: aa1206b410664937ae11077735999fff, type: 3}
        floatParameter: 0.75
        intParameter: -3
        messageOptions: 0
      - time: 1
        functionName: Finish
        data: end
        objectReferenceParameter: {instanceID: 0}
        floatParameter: -0.5
        intParameter: 4
        messageOptions: 1
""")

# Flip the front axis to exercise nonzero root yaw across the loop boundary.
(directory / "HumanTurn.fbx").write_text(replace_once(
    data, 'FrontAxisSign", "int", "Integer", "",-1', 'FrontAxisSign", "int", "Integer", "",1'))
(directory / "HumanTurn.fbx.meta").write_text(
    (directory / "HumanLoop.fbx.meta").read_text().replace("548c97de", "548d97de"))

(directory / "HumanMirror.fbx").write_bytes((directory / "HumanTurn.fbx").read_bytes())
(directory / "HumanMirror.fbx.meta").write_text(
    (directory / "HumanTurn.fbx.meta").read_text().replace("548d97de", "548e97de").replace(
        "      keepOriginalOrientation: 1", """      keepOriginalOrientation: 1
      mirror: 1
      heightFromFeet: 1
      keepOriginalPositionY: 0
      cycleOffset: 0.25"""))

# Animate a non-skeleton mesh and its shape alongside a mapped arm.
rig = (directory / "AutoHuman.fbx").read_text()
deformed = (directory / "Deformed.fbx").read_text()
shapes = deformed[deformed.index("    Geometry: 930,"):deformed.index("}\nConnections:  {")]
rig = replace_once(rig, "    Count: 46\n", "    Count: 49\n")
rig = replace_once(rig, '    ObjectType: "Geometry" {\n        Count: 1', '''    ObjectType: "Geometry" {
        Count: 2
    }
    ObjectType: "Deformer" {
        Count: 2''')
rig = replace_once(rig, "}\nConnections:  {\n", shapes + '''}
Connections:  {
    C: "OO",931,98765
    C: "OO",932,931
    C: "OO",930,932
''')
data = animate(rig, 49, [
    ("R", {"X": 0, "Y": 0, "Z": 0}, "Z", 35, 12, "Lcl Rotation"),
    ("T", {"X": 0, "Y": 0, "Z": 0}, "X", 100, 90, "Lcl Translation"),
    ("DeformPercent", {"DeformPercent": 0}, "DeformPercent", 100, 932, "DeformPercent"),
])
(directory / "HumanShape.fbx").write_text(data)
(directory / "HumanShape.fbx.meta").write_text(
    (directory / "Wave.fbx.meta").read_text().replace("548a97de", "826c72f3"))

with (directory / "HumanShape.fbx.meta").open("a") as meta:
    meta.write("""    clipAnimations:
    - serializedVersion: 16
      name: Mixed
      takeName: Motion
      firstFrame: 6
      lastFrame: 24
      hasAdditiveReferencePose: 1
      additiveReferencePoseFrame: 2
      maskType: 0
      transformMask:
      - path: Body
        weight: 1
""")

# Disable each Humanoid body part independently, then include an unmasked control.
(directory / "MaskedWave.fbx").write_bytes((directory / "Wave.fbx").read_bytes())
meta = (directory / "Wave.fbx.meta").read_text().replace("548a97de", "867b12cf") + "    clipAnimations:\n"
for i in range(14):
    body = ''.join("00000000" if j == i else "01000000" for j in range(13))
    meta += f"""    - serializedVersion: 16
      name: Part{i}
      takeName: Motion
      firstFrame: 0
      lastFrame: 30
      maskType: 0
      bodyMask: {body}
"""
(directory / "MaskedWave.fbx.meta").write_text(meta)

(directory / "HumanAdd.fbx").write_bytes((directory / "Wave.fbx").read_bytes())
(directory / "HumanAdd.fbx.meta").write_text(
    (directory / "Wave.fbx.meta").read_text().replace("548a97de", "548f97de") + """    clipAnimations:
    - serializedVersion: 16
      name: Inside
      takeName: Motion
      firstFrame: 6
      lastFrame: 24
      hasAdditiveReferencePose: 1
      additiveReferencePoseFrame: 10.5
    - serializedVersion: 16
      name: Outside
      takeName: Motion
      firstFrame: 6
      lastFrame: 24
      hasAdditiveReferencePose: 1
      additiveReferencePoseFrame: 2
    - serializedVersion: 16
      name: After
      takeName: Motion
      firstFrame: 6
      lastFrame: 24
      hasAdditiveReferencePose: 1
      additiveReferencePoseFrame: 28
""")

# Use Unity's keyframe reduction on the same fingers and resample the imported clip.
(directory / "GripReduced.fbx").write_bytes((directory / "Grip.fbx").read_bytes())
(directory / "GripReduced.fbx.meta").write_text(
    (directory / "Grip.fbx.meta").read_text()
    .replace("548a97de", "648a97de")
    .replace("animationCompression: 0", "animationCompression: 1"))

# The second channel can be the only keyed one. Its ordinal still counts the first.
def shared_motion():
    source = (directory / "SharedName.fbx").read_text()
    # Reserve 940..949 for the animation objects.
    for old in (940, 941, 942):
        source = source.replace(str(old), str(old + 100))
    curves = [
        ("DeformPercent", {"DeformPercent": 10}, "DeformPercent", 30, 932, "DeformPercent"),
        ("DeformPercent", {"DeformPercent": 20}, "DeformPercent", 80, 1042, "DeformPercent"),
    ]
    for mode in ("Both", "Reverse", "First", "Second"):
        tracks = [("T", {"X": 0, "Y": 200, "Z": 0}, "X", 100, 2, "Lcl Translation"),
                  ("R", {"X": 0, "Y": 0, "Z": 0}, "Z", 30, 2, "Lcl Rotation")]
        tracks.extend(reversed(curves) if mode == "Reverse" else curves)
        data = animate(source, 18, tracks)
        if mode == "First":
            data = replace_once(data, '    C: "OP",948,1042,"DeformPercent"\n', '')
        elif mode == "Second":
            data = replace_once(data, '    C: "OP",946,932,"DeformPercent"\n', '')
        (directory / f"Shared{mode}.fbx").write_text(data)


shared_motion()

component_clip("Cam", "RollMotion", [
    scalar("Roll", 37, -30, 200),
    scalar("FocusDistance", 321, 500, 200),
    scalar("FilmOffsetX", .15, .3, 200),
    scalar("NearPlane", 23, 43, 200),
])
component_clip("Cam", "TargetMotion", [
    ("T", {"X": 300, "Y": 200, "Z": 100}, "X", -100, 2, "Lcl Translation"),
    ("T", {"X": 0, "Y": 400, "Z": 0}, "Z", 200, 4, "Lcl Translation"),
    scalar("Roll", 37, -30, 200),
    scalar("FocusDistance", 321, 500, 200),
])

for i, (source, prop) in enumerate([(9, "Translation"), (10, "Rotation"), (11, "Scaling"),
                                    (13, "Arm.Offset T"), (14, "Tip.Offset R"), (18, "RotationOffset"),
                                    (19, "AimVector"), (19, "UpVector"), (19, "WorldUpVector")]):
    base = (directory / f"Follow{source}.fbx").read_text()
    base = base.replace("Count: 4", "Count: 8", 1)
    base = base.replace(f'P: "{prop}", "Vector3D", "Vector", "",', f'P: "{prop}", "Vector3D", "Vector", "A",')
    # Cross the Euler angle boundary on rotation and aim constraints.
    axis = {2: "Y", 3: "Z", 7: "Y", 8: "Z"}.get(i, "X")
    endpoint = 221 if i in (1, 5) else 50
    channels = [scalar("Weight", 65, 45, 99), scalar("Arm.Weight", 30, 80, 99),
                scalar("Tip.Weight", 70, 20, 99), (prop, {"X": 10, "Y": 20, "Z": 30}, axis, endpoint, 99, prop)]
    model = directory / f"MotionFollow{i}.fbx"
    model.write_text(animate(base, 8, channels))
    model.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 40ff00000000000000000000000000{i:02}
ModelImporter:
  serializedVersion: 22200
  animations:
    importConstraints: 1
""")

# Key scalar user properties on the root, a descendant and a mesh node.
for i in range(13):
    base = (directory / "Sample.fbx").read_text().replace("Count: 3", "Count: 8")
    types = {
        3: ["Number"] * 4,
        6: ["Float", "float", "Double", "Real"],
        7: ["Number"] * 4,
        8: ["Vector3D", "Color", "Integer", "KString"],
        9: ["double"] * 4,
    }.get(i, ["Number", "double", "bool", "int"])
    names = ["Speed", "Grip", "Enabled", "Mode"]
    if i == 2:
        names = ["Speed"] * 4
    if i == 3:
        names = ["A B", "A.B", "A:B", "A|B"]
    channels = []
    for target, (name, kind) in enumerate(zip(names, types), 1):
        marker = f'            P: "Lcl Translation", "Lcl Translation", "", "A",0,{target * 100},0'
        flag = "A" if i == 4 else "AU"
        base = replace_once(base, marker, marker + f'\n            P: "{name}", "{kind}", "", "{flag}",0')
        channels.append(scalar(name, 0, 1 if target == 3 else target + 4, target))
    text = animate(base, 8, channels)
    if i == 12:
        text = text.replace("KeyTime: *2", "KeyTime: *3").replace(
            f"a: 0,{FBX_SECOND}", f"a: 0,{FBX_SECOND // 2},{FBX_SECOND}")
        text = text.replace("KeyValueFloat: *2 {\n            a: 0,", "KeyValueFloat: *3 {\n            a: 0,8,")
        text = text.replace("KeyAttrRefCount: *1 {\n            a: 2", "KeyAttrRefCount: *1 {\n            a: 3")
    options = {10: "    animationCompression: 0\n", 11: """    clipAnimations:
    - name: Partial
      takeName: Motion
      firstFrame: 6
      lastFrame: 24
"""}.get(i, "")
    path = directory / f"CustomMotion{i}.fbx"
    path.write_text(text)
    path.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 790000000000000000000000000000{i:02}
ModelImporter:
  serializedVersion: 22200
  animations:
    importAnimatedCustomProperties: {int(i != 1)}
{options}  animationType: {2 if i == 5 else 1}
""")


def material_clip(name, mode, source, count, channels, series, index):
    path = directory / f"{name}{index}.fbx"
    path.write_text(animate(source, count, channels))
    path.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 7a{series}000000000000000000000000000{index:02}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")


def color_curve(prop, axis="X", material=900, end=.1):
    return prop, {"X": 1, "Y": .25, "Z": .125}, axis, end, material, prop


colored = (directory / "Colored.fbx").read_text()
colored = colored.replace('    Count: 4\n    ObjectType:', '    Count: 8\n    ObjectType:')
colored = colored.replace('            P: "DiffuseFactor"', '''            P: "EmissiveColor", "Color", "", "A",0.2,0.4,0.6
            P: "EmissiveFactor", "Number", "", "A",1
            P: "TransparencyFactor", "Number", "", "A",0.2
            P: "Opacity", "Number", "", "A",0.8
            P: "DiffuseFactor"''')
for i in range(9):
    color = "DiffuseColor" if i < 3 else "EmissiveColor"
    factor = "DiffuseFactor" if i < 3 else "EmissiveFactor"
    channels = [color_curve(color), scalar("TransparencyFactor", .2, .7, 900),
                scalar("Opacity", .8, .1, 900), scalar(factor, 1, .5, 900)]
    if i >= 6:
        channels[-1] = ("T", {"X": 0, "Y": 200, "Z": 0}, "X", 100, 2, "Lcl Translation")
    material_clip("MaterialMotion", i % 3, colored, 8, channels, "b", i)

for j, prop in enumerate(["DiffuseColor", "EmissiveColor", "DiffuseFactor", "EmissiveFactor",
                          "TransparencyFactor", "Opacity", "TransparentColor", "SpecularColor",
                          "Shininess", "ShininessExponent", "SpecularFactor", "ReflectionFactor"]):
    text = colored.replace('"lambert"', '"phong"')
    if f'P: "{prop}"' not in text:
        kind, value = ("Color", "0.2,0.4,0.6") if "Color" in prop else ("Number", "1")
        marker = '            P: "DiffuseFactor"'
        text = text.replace(marker, f'            P: "{prop}", "{kind}", "", "A",{value}\n' + marker)
    curve = color_curve(prop) if "Color" in prop else scalar(prop, .2, .7, 900)
    for mode in (1, 2):
        material_clip("OneMat", mode, text, 8, [curve], "c", 2 * j + mode - 1)

multi = (directory / "Multi.fbx").read_text().replace('    Count: 4\n    ObjectType:', '    Count: 9\n    ObjectType:')
skin = (directory / "Deformed.fbx").read_text().replace("Count: 15", "Count: 16")
skin = skin.replace('    ObjectType: "Model"', '''    ObjectType: "Material" {
        Count: 1
    }
    ObjectType: "Model"''')
skin = skin.replace("Objects:  {\n", "Objects:  {\n" + colored[colored.index("    Material: 900"):colored.index("    Geometry:")])
skin = skin.replace("Connections:  {\n", 'Connections:  {\n    C: "OO",900,4\n')
unassigned_skin = skin
material_layer = colored[colored.index("        LayerElementMaterial:"):colored.index("        Layer: 0")]
skin = skin.replace("        GeometryVersion: 124\n", "        GeometryVersion: 124\n" + material_layer + """        Layer: 0 {
            Version: 100
            LayerElement: {
                Type: "LayerElementMaterial"
                TypedIndex: 0
            }
        }
""", 1)
for i in range(16):
    if i < 6:
        text, count = multi, 9
        channels = [color_curve("DiffuseColor", material=900 + i // 2)] if i < 4 else [
            color_curve("DiffuseColor"), color_curve("DiffuseColor", material=901, end=.95)]
    elif i < 10:
        text, count = colored.replace('            P: "DiffuseFactor"', '''            P: "TransparentColor", "Color", "", "A",0.2,0.4,0.6
            P: "DiffuseFactor"'''), 8
        channels = [color_curve("TransparentColor", "Y" if i < 8 else "Z")]
    else:
        text, count = (unassigned_skin if i >= 14 else skin), 16
        channels = [color_curve("DiffuseColor", "Y"), color_curve("EmissiveColor", "Z")]
        if i >= 12:
            channels.append(scalar("TransparencyFactor", .2, .7, 900))
    material_clip("MultiMotion", 1 + i % 2, text, count, channels, "d", i)

# Exercise shape displacement, a rotated child and shared bone influences independently.
source = (directory / "Deformed.fbx").read_text()
for i in range(8):
    text = source
    if i & 1:
        text = replace_once(text, "a: 0,0,50", "a: -200,-300,50")
    if i & 2:
        text = replace_once(text, '"A",0,300,0', '"A",100,300,0\n'
                            '            P: "Lcl Rotation", "Lcl Rotation", "", "A",0,0,35')
    if i & 4:
        text = replace_once(text, "a: 0.5,1", "a: 0.5,0.5")
        text = replace_once(text, "Indexes: *2 {\n            a: 0,1\n        }\n        Weights: *2 {\n            a: 1,0.5",
                            "Indexes: *3 {\n            a: 0,1,2\n        }\n        Weights: *3 {\n            a: 1,0.5,0.5")
    (directory / f"Bound{i}.fbx").write_text(text)

for i, target in enumerate((2, 3, 4)):
    data = animate(source, 15, [("T", {"X": 0, "Y": 777, "Z": -50}, "X", 500, target, "Lcl Translation")])
    (directory / f"BoundMove{i}.fbx").write_text(data)

# Unkeyed position and scale axes differ between the initial pose and playback.
data = animate(source, 15, [
    ("T", {"X": 0, "Y": 777, "Z": -50}, "X", 500, 3, "Lcl Translation"),
    ("S", {"X": 1, "Y": 3, "Z": 2}, "X", 1.5, 3, "Lcl Scaling"),
    ("R", {"X": 40, "Y": 25, "Z": 0}, "Z", 45, 3, "Lcl Rotation"),
])
(directory / "BoundMove3.fbx").write_text(data)

# Whole takes use the importer wrap mode. Slices have independent modes.
for mode in (0, 1, 2, 4, 8):
    name = f"OldClip{mode}"
    (directory / f"{name}.fbx").write_bytes((directory / "Animated.fbx").read_bytes())
    (directory / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 775b{mode:028d}
ModelImporter:
  serializedVersion: 22200
  animations:
    animationWrapMode: {mode}
  animationType: 1
  importAnimation: 1
""")
for rig in (1, 2):
    name = f"OldSplit{rig}"
    (directory / f"{name}.fbx").write_bytes((directory / "Split.fbx").read_bytes())
    meta = (directory / "Split.fbx.meta").read_text()
    meta = replace_once(meta, "1234567890abcdef1234567890abcdef", f"775c{rig:028d}")
    meta = replace_once(meta, "animationType: 2", f"animationType: {rig}")
    meta = replace_once(meta, "  animations:", "  animations:\n    animationWrapMode: 2")
    meta = replace_once(meta, "name: Early", "name: Early\n      wrapMode: 4")
    (directory / f"{name}.fbx.meta").write_text(meta)

# Legacy generation can create empty players and same-name clips on different owners.
def legacy_player(name, model, guid, mode, enabled):
    (directory / f"{name}.fbx").write_bytes((directory / f"{model}.fbx").read_bytes())
    (directory / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: {guid}
ModelImporter:
  serializedVersion: 22200
  animations:
    legacyGenerateAnimations: {mode}
  animationType: 1
  importAnimation: {enabled}
""")


for i, model in enumerate(("Animated", "MotionLamp", "NoKeys", "EmptyTake", "Deformed", "SoloTravel", "Cam")):
    for mode in range(5):
        legacy_player(f"LegacyRig{i}{mode}", model, f"77bd{i:026d}{mode:02d}", mode, 1)
# Compare weighted vertices, rigid descendants, a moving root and large rotation arcs.
base_clip = (directory / "Animated.fbx").read_text()
rigid = base_clip.replace('    C: "OO",910,98765\n', '').replace('    C: "OO",4,1', '    C: "OO",4,2')
cases = [rigid, rigid.replace('    C: "OO",931,98765\n', ''),
         replace_once(base_clip, "0,0,0,100,0,0,0,100,0", "0,0,0,1000,0,0,0,100,0"),
         replace_once(base_clip, "a: 0,30\n", "a: 0,180\n")]
for target in (4, 3, 1):
    data = base_clip
    for channel in (942, 944, 946):
        data = replace_once(data, f'C: "OP",{channel},2,', f'C: "OP",{channel},{target},')
    cases.append(data)
for i, data in enumerate(cases):
    name = f"LegacyBounds{i}"
    legacy_player(name, "Animated", f"72bf{i:028d}", 4, 1)
    (directory / f"{name}.fbx").write_text(data)

# Move a child bone independently, with or without each deformer.
for i in range(16):
    name = f"LegacySkin{i}"
    legacy_player(name, "LegacyBounds5", f"72ef{i:028d}", i // 4 + 1, 1)
    path = directory / f"{name}.fbx"
    text = path.read_text()
    if i & 1:
        text = replace_once(text, '    C: "OO",931,98765\n', '')
    if i & 2:
        text = replace_once(text, '    C: "OO",910,98765\n', '')
    path.write_text(text)

# Two mesh instances can share a skeleton or use disjoint bone palettes.
def legacy_pair(i):
    def section(start, end):
        return base_clip[base_clip.index("    " + start):base_clip.index("    " + end)]

    body = section("Model: 4,", "NodeAttribute: 901,")
    armor = body.replace('4, "Model::Body"', '5, "Model::Armor"').replace("0,400,0", "0,500,0")
    geo = section("Geometry: 98765,", "Model: 1,").replace("98765", "98764").replace("Triangle", "Armor")
    geo = geo.replace("100,0,0,0,100", "200,0,0,0,100")
    skin = section("Deformer: 910,", "Pose: 920,").replace("91", "96").replace("Body", "Armor")
    text = base_clip.replace(body, armor + body if i < 8 and i & 1 else body + armor)
    text = text.replace("    Geometry: 98765,", geo + skin + "    Geometry: 98765,")
    link = '    C: "OO",4,1\n'
    other = '    C: "OO",5,1\n'
    text = text.replace(link, other + link if i < 8 and i & 2 else link + other)
    text = text.replace('    C: "OO",98765,4\n', '''    C: "OO",98765,4
    C: "OO",98764,5
    C: "OO",960,98764
    C: "OO",961,960
    C: "OO",962,960
    C: "OO",2,961
    C: "OO",3,962
''')
    text = text.replace("Count: 25", "Count: 30")
    for kind, count, add in [("Geometry", 2, 1), ("Model", 4, 1), ("Deformer", 5, 3)]:
        prefix = f'ObjectType: "{kind}" {{\n        Count: '
        text = replace_once(text, prefix + str(count), prefix + str(count + add))
    if 8 <= i < 16:
        if i % 2 == 0:
            text = text.replace('    C: "OO",960,98764\n', '')
            if i % 4 == 2:
                text = text.replace('C: "OO",98764,5', 'C: "OO",98764,2')
        else:
            text = text.replace('    C: "OO",961,960\n', '')
            if i % 4 == 3:
                text = text.replace('C: "OO",3,2', 'C: "OO",3,1').replace('    C: "OO",912,910\n', '')
    elif i >= 16:
        if i % 2 == 0:
            text = text.replace('    C: "OO",910,98765\n', '')
        else:
            text = text.replace('C: "OO",98764,5', 'C: "OO",98765,5')
    name = f"LegacyPair{i}"
    mode = 2 if 4 <= i < 8 else 3 if 12 <= i < 16 or i >= 18 else 1
    legacy_player(name, "Animated", f"438a{i:028d}", mode, 1)
    (directory / f"{name}.fbx").write_text(text)


for i in range(20):
    legacy_pair(i)

# A MeshCollider uses the MeshFilter when present, otherwise the bone-free shape mesh.
collider_sources = [
    "LegacyPair10", "LegacyPair14", "LegacyPair8", "LegacyRig00", "LegacyRig01", "LegacyRig04",
    "LegacySkin2", "LegacyBounds0", "LegacyPair0", "LegacySkin3", "LegacySkin2", "VisibilityOnlyShape",
    "NoCluster0", "NoCluster2", "NoCluster1", "NoCluster3", "Deformed", "ShapeWeights",
] + [f"NoCluster{i}" for i in range(8)]
for i, source in enumerate(collider_sources):
    name = f"LegacyHit{i}"
    (directory / f"{name}.fbx").write_bytes((directory / f"{source}.fbx").read_bytes())
    if i < 10 or i >= 18:
        meta = (directory / f"{source}.fbx.meta").read_text().splitlines()
        meta[1] = f"guid: 918f{i:028d}"
        if i < 10:
            meta.append("  meshes:")
    else:
        meta = ["fileFormatVersion: 2", f"guid: 918f{i:028d}", "ModelImporter:",
                "  serializedVersion: 22200", "  meshes:", f"    optimizeBones: {i % 2}"]
    (directory / f"{name}.fbx.meta").write_text("\n".join(meta) + "\n    addColliders: 1\n")

legacy_player("CheckAnimated", "Animated", "7c2175be991e849509dd29cd12ee3719", 4, 0)
legacy_player("CheckSample", "Sample", "77bf0000000000000000000000000001", 4, 1)
legacy_player("CheckLightOnly", "MotionLamp", "77bf0000000000000000000000000002", 2, 1)
light_only = directory / "CheckLightOnly.fbx"
light_only.write_text(replace_once(light_only.read_text(), '    C: "OO",98765,4\n', ''))

# Keep a skinned renderer while toggling camera and light import on all rig types.
for i, model in enumerate(("Animated", "Animated", "Human")):
    base = (directory / f"{model}.fbx").read_text()
    marker = "}\nConnections:  {\n"
    if i == 2:
        base = base.replace('    ObjectType: "Geometry" {\n        Count: 1', '    ObjectType: "Deformer" {\n        Count: 2\n    }\n    ObjectType: "Geometry" {\n        Count: 2')
        base = replace_once(base, "    Count: 46\n", "    Count: 49\n")
        skin = (directory / "Deformed.fbx").read_text()
        shape = skin[skin.index("    Geometry: 930,"):skin.index(marker)]
        base = base.replace(marker, shape + marker + '    C: "OO",931,98765\n    C: "OO",932,931\n    C: "OO",930,932\n')
    for j, kind in enumerate(("", "Light", "Camera", "Light", "Camera")):
        name = f"MixedRig{i}{j}"
        text = base
        if kind:
            extra = f'''    Model: 710, "Model::Optic", "{kind}" {{
        Version: 232
        Properties70:  {{
            P: "DefaultAttributeIndex", "int", "Integer", "",0
        }}
    }}
    NodeAttribute: 711, "NodeAttribute::Optic", "{kind}" {{
        TypeFlags: "{kind}"
    }}
'''
            total, models, attributes = (49, 23, 21) if i == 2 else (25, 4, 2)
            text = replace_once(base, f"    Count: {total}\n", f"    Count: {total+2}\n")
            for category, count in (("Model", models), ("NodeAttribute", attributes)):
                key = f'    ObjectType: "{category}" {{\n        Count: '
                text = replace_once(text, key + str(count), key + str(count + 1))
            text = text.replace(marker, extra + marker + '    C: "OO",710,1\n    C: "OO",711,710\n')
        (directory / f"{name}.fbx").write_text(text)
        meta = (directory / "Human.fbx.meta").read_text() if i == 2 else f"""fileFormatVersion: 2
guid: aa1206b410664937ae11077735999fff
ModelImporter:
  serializedVersion: 22200
  animationType: {i+1}
  avatarSetup: 1
  importAnimation: 1
"""
        meta = meta.replace("aa1206b410664937ae11077735999fff", f"8bdc{i:026d}{j:02d}")
        (directory / f"{name}.fbx.meta").write_text(meta + f"""  meshes:
    importLights: {int(j < 3)}
    importCameras: {int(j < 3)}
""")

# Generic and Humanoid imports retain optional exposed paths on optimized hierarchies.
for rig, model in enumerate(("Animated", "MixedRig11", "Human", "MixedRig20", "Sample")):
    human = rig in (2, 3)
    paths = ("Hips", "Hips/Spine/Chest") if human else ("Arm", "Arm/Tip")
    alternate = {2: "Chest", 3: "Other/Chest"}.get(rig, "Missing")
    for case, exposed in enumerate(((), paths[:1], paths[1:], paths, (alternate,))):
        name = f"Optimized{rig}{case}"
        (directory / f"{name}.fbx").write_bytes((directory / f"{model}.fbx").read_bytes())
        meta = (directory / "Human.fbx.meta").read_text() if human else """fileFormatVersion: 2
guid: aa1206b410664937ae11077735999fff
ModelImporter:
  serializedVersion: 22200
  animationType: 2
  avatarSetup: 1
"""
        meta = meta.replace("aa1206b410664937ae11077735999fff", f"9bdc{rig:026d}{case:02d}")
        meta += "  animations:\n    optimizeGameObjects: 1\n"
        if exposed:
            meta += "    extraExposedTransformPaths:\n" + "".join(f"    - {path}\n" for path in exposed)
        (directory / f"{name}.fbx.meta").write_text(meta)
