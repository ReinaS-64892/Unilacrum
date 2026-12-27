# SPDX-License-Identifier: AGPL-3.0-or-later
"""Generate synthetic skeleton branches and exceptional cluster weights."""
from pathlib import Path
import sys

directory = Path(sys.argv[1])
base = (directory / "Deformed.fbx").read_text()
marker = "}\nConnections:  {\n"


def save(name, text, optimize=0):
    (directory / f"{name}.fbx").write_text(text)
    guid = name.encode().hex().ljust(32, '0')
    (directory / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: {guid}
ModelImporter:
  serializedVersion: 22200
  meshes:
    optimizeBones: {optimize}
""")


def weights(arm, tip):
    return base.replace("a: 1,0.5", "a: " + arm).replace("a: 0.5,1", "a: " + tip)


def disconnect(text, node):
    cluster = 909 + node
    return text.replace(f'    C: "OO",{cluster},910\n', '').replace(f'    C: "OO",{node},{cluster}\n', '')


def reverse(text):
    return text.replace('911,910\n    C: "OO",912,910', '912,910\n    C: "OO",911,910')


def as_null(text, node, name):
    return text.replace(f'    C: "OO",{899+node},{node}\n', '').replace(
        f'"Model::{name}", "LimbNode"', f'"Model::{name}", "Null"')


def auxiliary(parent, kind="LimbNode", children=0):
    text = base
    for i in range(children + 1):
        name = "Aux" if not i else f"Child{i-1}"
        model, attr = 5+i, 903+i
        extra = f'''    Model: {model}, "Model::{name}", "{kind}" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Translation", "Lcl Translation", "", "A",100,20,0
        }}
    }}
    NodeAttribute: {attr}, "NodeAttribute::{name}", "{kind}" {{
        TypeFlags: "{"Skeleton" if kind == "LimbNode" else "Null"}"
    }}
'''
        text = text.replace(marker, extra + marker + f'    C: "OO",{model},{parent}\n    C: "OO",{attr},{model}\n')
        parent = model
    text = text.replace("Count: 15", f"Count: {17+2*children}")
    for category, count in (("Model", 4), ("NodeAttribute", 2)):
        key = f'ObjectType: "{category}" {{\n        Count: '
        text = text.replace(key + str(count), key + str(count+1+children))
    return text


empty = base.replace("Indexes: *2 {\n            a: 1,2", "Indexes: *0 {\n            a: ")
empty = empty.replace("Weights: *2 {\n            a: 0.5,1", "Weights: *0 {\n            a: ")
zero = weights("0,0", "0,0")
for mode in (0, 1):
    for i, text in enumerate((base, weights("1,0.5", "0,0"), weights("0,0", "0.5,1"), zero,
                              weights("1,0.5", "0.00001,0"), empty)):
        save(f"Unused{i}{mode}", text, mode)
    for i, text in enumerate((disconnect(base, 3), disconnect(base, 2), reverse(zero), weights("1,-0.1", "0,1"),
                              weights("1,-0.1", "-0.2,1"), weights("1,0.0004", "0.0005,1"))):
        save(f"ExtraBone{i}{mode}", text, mode)
for i, pair in enumerate((("1,-0.4", "0.5,1"), ("1,0.5", "-0.4,1"), ("1,-0.5", "-0.3,-1"),
                          ("1,0", "0.00001,0.00001"), ("1,0.00001", "0.00002,0.00001"), ("1,-1", "1,1"))):
    save(f"Signed{i}", weights(*pair), 1)

for i, parent in enumerate((3, 2, 1, 3, 2, 1, 4, 0)):
    save(f"AuxBone{i}", auxiliary(parent, "Null" if 3 <= i <= 5 else "LimbNode"))

all_tip = disconnect(base, 2).replace("Indexes: *2 {\n            a: 1,2", "Indexes: *3 {\n            a: 0,1,2")
all_tip = all_tip.replace("Weights: *2 {\n            a: 0.5,1", "Weights: *3 {\n            a: 1,0.5,1")
aux = auxiliary(1)
for i, text in enumerate((all_tip, disconnect(aux, 2), disconnect(aux, 3), disconnect(auxiliary(2), 2), reverse(base))):
    save(f"Palette{i}", text)

start, end, first = aux.index("    Model: 5,"), aux.index(marker), aux.index("    Model: 2,")
reordered = aux[:first] + aux[start:end] + aux[first:start] + aux[end:]
siblings = base.replace('    C: "OO",3,2', '    C: "OO",3,1')
variants = (reordered, aux.replace("Arm", "Zzz").replace("Aux", "Aaa"), as_null(aux, 2, "Arm"),
            as_null(aux, 3, "Tip"), aux.replace('    C: "OO",3,2', '    C: "OO",3,1'))
for i, text in enumerate(variants):
    save(f"OrderBone{i}", text)
swap = siblings.replace('    C: "OO",2,1\n    C: "OO",3,1', '    C: "OO",3,1\n    C: "OO",2,1')
nulls = as_null(as_null(base, 2, "Arm"), 3, "Tip")
for i, text in enumerate((siblings, swap, siblings.replace("Arm", "Zzz"), nulls, variants[4],
                          variants[2], variants[3], disconnect(reordered, 2))):
    save(f"Branch{i}", text, int(i in (4, 5, 6)))

for i, (parent, tip, children) in enumerate(((4, 1, 0), (4, 2, 1), (1, 2, 1), (1, 2, 2),
                                              (1, 2, 3), (2, 1, 1), (1, 1, 0), (1, 1, 1))):
    text = auxiliary(parent, children=children).replace('    C: "OO",3,2', f'    C: "OO",3,{tip}')
    if i == 6:
        text = text.replace('    C: "OO",5,1\n', '').replace('    C: "OO",3,1\n', '    C: "OO",3,1\n    C: "OO",5,1\n')
    save(f"Tree{i}", text)

# An empty skin deformer differs from a mesh with no connected skin.
for i in range(8):
    text = base.replace('    C: "OO",911,910\n', '').replace('    C: "OO",912,910\n', '')
    if i & 2:
        text = text.replace('    C: "OO",931,98765\n', '')
    if i & 4:
        text = text.replace('    C: "OO",910,98765\n', '')
    save(f"NoCluster{i}", text, i & 1)

# A singular root has no inverse, but the skinned mesh still has its own bounds.
for i, scale in enumerate(("0,1,1", "1,0,1", "1,1,0", "0,0,0")):
    for j, y in enumerate((200, 300)):
        translation = f'"A",0,{y},0'
        scaling = f'\n            P: "Lcl Scaling", "Lcl Scaling", "", "A",{scale}'
        save(f"ZeroScale{i+4*j}", base.replace(translation, translation + scaling), j)

for i in range(8):
    text = auxiliary(2)
    target = ['100,20,0', '0,200,0', '0,300,0', '0,400,0'][i%4]
    key = '"A",' + target
    extra = '\n            P: "Lcl Scaling", "Lcl Scaling", "", "A",0,2,1'
    if i >= 4:
        extra += '\n            P: "Lcl Rotation", "Lcl Rotation", "", "A",20,30,40'
    save(f"Collapse{i}", text.replace(key, key + extra))
