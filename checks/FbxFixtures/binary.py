# SPDX-License-Identifier: AGPL-3.0-or-later
"""A minimal self-authored binary FBX 7400 triangle for reference testing."""
from pathlib import Path
from struct import pack
import sys

data = bytearray(b"Kaydara FBX Binary  \x00\x1a\x00" + pack("<I", 7400))

def prop(x):
    if isinstance(x, str):
        raw = x.encode()
        return b"S" + pack("<I", len(raw)) + raw
    if isinstance(x, float):
        return b"D" + pack("<d", x)
    if isinstance(x, int):
        return b"I" + pack("<i", x)
    return x

def uid(n):
    return b"L" + pack("<q", n)

def array(kind, values):
    raw = pack("<" + kind * len(values), *values)
    return kind.encode() + pack("<III", len(values), 0, len(raw)) + raw

def node(name, props=(), children=()):
    start = len(data)
    data.extend(bytes(13))
    data.extend(name.encode())
    payload = b"".join(map(prop, props))
    data.extend(payload)
    for child in children:
        node(*child)
    if children:
        data.extend(bytes(13))
    data[start:start+13] = pack("<IIIB", len(data), len(props), len(payload), len(name))

node("FBXHeaderExtension", (), [("FBXHeaderVersion", [1003]), ("FBXVersion", [7400])])
axes = [("UpAxis", 1), ("UpAxisSign", 1), ("FrontAxis", 2), ("FrontAxisSign", -1),
        ("CoordAxis", 0), ("CoordAxisSign", 1)]
settings = [("P", [key, "int", "Integer", "", val]) for key, val in axes]
settings.append(("P", ["UnitScaleFactor", "double", "Number", "", 1.0]))
node("GlobalSettings", (), [("Version", [1000]), ("Properties70", (), settings)])
node("Documents", (), [("Count", [1]), ("Document", [uid(200), "Scene", "Scene"], [("RootNode", [uid(0)])])])
node("Definitions", (), [("Version", [100]), ("Count", [5]), ("ObjectType", ["Model"], [("Count", [4])]),
                         ("ObjectType", ["Geometry"], [("Count", [1])])])
objects = [("Geometry", [uid(100), "Triangle\x00\x01Geometry", "Mesh"], [
    ("Vertices", [array("d", [0,0,0, 100,0,0, 0,100,0])]),
    ("PolygonVertexIndex", [array("i", [0,1,-3])]), ("GeometryVersion", [124])])]
for i, name in enumerate(["Rig", "Arm", "Tip", "Body"], 1):
    translation = ("P", ["Lcl Translation", "Lcl Translation", "", "A", 0.0, i*100.0, 0.0])
    objects.append(("Model", [uid(i), name + "\x00\x01Model", "Mesh" if i == 4 else "Null"],
                    [("Version", [232]), ("Properties70", (), [translation])]))
node("Objects", (), objects)
node("Connections", (), [("C", ["OO", uid(a), uid(b)]) for a,b in [(1,0),(2,1),(3,2),(4,1),(100,4)]])
data.extend(bytes(13))
Path(sys.argv[1]).write_bytes(data)
