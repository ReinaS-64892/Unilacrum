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
    if len(channels) != 4:
        raise ValueError("Fixture definitions require four curves")
    unit = '        P: "UnitScaleFactor", "double", "Number", "",1\n'
    text = replace_once(text, unit, unit + f'''        P: "TimeMode", "enum", "", "",6
        P: "TimeSpanStart", "KTime", "Time", "",0
        P: "TimeSpanStop", "KTime", "Time", "",{FBX_SECOND}
''')
    text = replace_once(text, f"    Count: {objects_before}\n", f"    Count: {objects_before + 10}\n")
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
''')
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
body_mask = "01000000" * 5 + "00000000" + "01000000" * 7
for asset, guid, data in [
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
      maskType: 0
      bodyMask: {body_mask}
      transformMask:"""
        meta += "\n" if paths else " []\n"
        for path, weight in paths:
            meta += f"      - path: {path}\n        weight: {weight}\n"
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
