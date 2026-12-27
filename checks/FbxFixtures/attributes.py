# SPDX-License-Identifier: AGPL-3.0-or-later
"""Select a camera or light by index among FBX node attributes."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
source = (root / "Sample.fbx").read_text()
models = ""
connections = ""
# L = light, C = camera, M = shared mesh.
cases = [
    ("LC", 0), ("LC", 1), ("CL", 0), ("CL", 1), ("LL", 1), ("CC", 1),
    ("LC", 2), ("LC", -1), ("L", 1), ("C", 1), ("LL", 0), ("CC", 0),
    ("ML", 0), ("ML", 1), ("LM", 0), ("LM", 1), ("CM", 0), ("CM", 1),
    ("MC", 0), ("MC", 1), ("M", -1), ("M", 1),
]
labels = {"L": "Light", "C": "Camera", "M": "Mesh"}
attributes = 0
for i, (types, default) in enumerate(cases):
    name = f"Node{i:02}"
    models += f'''    Model: {100+i}, "Model::{name}", "{labels[types[0]]}" {{
        Version: 232
        Properties70:  {{
            P: "DefaultAttributeIndex", "int", "Integer", "",{default}
        }}
    }}
'''
    connections += f'    C: "OO",{100+i},1\n'
    for j, kind in enumerate(types):
        if kind == "M":
            connections += f'    C: "OO",98765,{100+i}\n'
            continue
        attributes += 1
        label = labels[kind]
        models += f'''    NodeAttribute: {200+i*2+j}, "NodeAttribute::{name}_{j}", "{label}" {{
        TypeFlags: "{label}"
        Properties70:  {{
            P: "LightType", "enum", "", "",{j}
            P: "Intensity", "Number", "", "A",{100+j*100}
            P: "ApertureMode", "enum", "", "",3
            P: "FocalLength", "Number", "", "A",{50+j*20}
        }}
    }}
'''
        connections += f'    C: "OO",{200+i*2+j},{100+i}\n'
source = source.replace("Count: 3", f"Count: {6+len(cases)+attributes}").replace("Count: 4\n", f"Count: {4+len(cases)}\n")
source = source.replace('    ObjectType: "Model"', f'''    ObjectType: "NodeAttribute" {{
        Count: {attributes}
    }}
    ObjectType: "Model"''')
marker = "}\nConnections:  {\n"
(root / "AttrPairs.fbx").write_text(source.replace(marker, models + marker + connections))

# Append a second attribute of the same type without any animation curves.
for kind, target in [("Lamp", 202), ("Cam", 200)]:
    text = (root / f"Motion{kind}.fbx").read_text()
    start = text.index(f"    NodeAttribute: {target},")
    end = text.index("\n    }\n", start) + 7
    extra = text[start:end].replace(f": {target},", ": 980,").replace('"A",175\n', '"A",25\n').replace('"A",60\n', '"A",15\n')
    link = f'    C: "OO",{target},{target-100}'
    text = text.replace(marker, extra + marker).replace(link, link + f'\n    C: "OO",980,{target-100}')
    text = text.replace("    Count: 28\n", "    Count: 29\n", 1)
    text = text.replace("        Count: 6\n", "        Count: 7\n")
    (root / f"AttrMotion{kind}.fbx").write_text(text)
    # Select the unanimated attribute, then reverse just the two connections.
    model = text.index(f"    Model: {target-100},")
    field = 'P: "DefaultAttributeIndex", "int", "Integer", "",0'
    offset = text.index(field, model)
    idle = text[:offset] + text[offset:].replace(field, field[:-1] + "1", 1)
    (root / f"AttrIdle{kind}.fbx").write_text(idle)
    other = f'    C: "OO",980,{target-100}'
    reverse = idle.replace(link + "\n" + other, other + "\n" + link)
    (root / f"AttrReverse{kind}.fbx").write_text(reverse)

# Two geometries on one node. Only the original geometry has deformers.
for source_name, prefix, count, geometries in [
        ("Sample", "MeshPair", 3, 1), ("Deformed", "SkinPair", 15, 2)]:
    source = (root / f"{source_name}.fbx").read_text()
    geometry = source[source.index("    Geometry: 98765"):source.index("    Model: 1,")]
    extra = geometry.replace("98765", "98764").replace("Triangle", "Other").replace("100,0,0", "250,0,0")
    source = source.replace(geometry, geometry + extra)
    source = source.replace(f"    Count: {count}\n", f"    Count: {count+1}\n", 1)
    header = 'ObjectType: "Geometry" {\n        Count: '
    source = source.replace(header + str(geometries), header + str(geometries+1))
    for reverse in (0, 1):
        links = ['    C: "OO",98765,4', '    C: "OO",98764,4']
        for index in range(-1, 3):
            text = source.replace(links[0], "\n".join(reversed(links) if reverse else links))
            if index >= 0:
                translation = '            P: "Lcl Translation", "Lcl Translation", "", "A",0,400,0'
                text = text.replace(translation, f'            P: "DefaultAttributeIndex", "int", "Integer", "",{index}\n' + translation)
            (root / f"{prefix}{reverse}{index+1}.fbx").write_text(text)
