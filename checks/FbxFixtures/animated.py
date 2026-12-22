"""Add a one-second animation to the synthetic Deformed FBX in the given directory."""
from pathlib import Path
import sys


FBX_SECOND = 46186158000


def replace_once(text, old, new):
    if text.count(old) != 1:
        raise ValueError(f"Expected one occurrence of {old!r} in Deformed.fbx")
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
text = (directory / "Deformed.fbx").read_text(encoding="utf-8")
unit = '        P: "UnitScaleFactor", "double", "Number", "",1\n'
text = replace_once(text, unit, unit + f'''        P: "TimeMode", "enum", "", "",6
        P: "TimeSpanStart", "KTime", "Time", "",0
        P: "TimeSpanStop", "KTime", "Time", "",{FBX_SECOND}
''')
text = replace_once(text, "    Count: 15\n", "    Count: 25\n")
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
channels = [
    ("T", {"X": 0, "Y": 200, "Z": 0}, "X", 100, 2, "Lcl Translation"),
    ("R", {"X": 0, "Y": 0, "Z": 0}, "Z", 30, 2, "Lcl Rotation"),
    ("S", {"X": 1, "Y": 1, "Z": 1}, "Y", 2, 2, "Lcl Scaling"),
    ("DeformPercent", {"DeformPercent": 0}, "DeformPercent", 100, 932, "DeformPercent"),
]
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
