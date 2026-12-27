# SPDX-License-Identifier: AGPL-3.0-or-later
from pathlib import Path
import sys

root = Path(sys.argv[1])


def siblings(source, labels):
    objects = links = ""
    for i, label in enumerate(labels):
        objects += f'''    Model: {10+i}, "Model::{label}", "Null" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Translation", "Lcl Translation", "", "A",{(i+1)*100},0,0
        }}
    }}
'''
        links += f'    C: "OO",{10+i},1\n'
    marker = '}\nConnections:  {\n'
    text = (root / source).read_text()
    assert marker in text
    return text.replace(marker, objects + marker + links).replace("Count: 4", f"Count: {4 + len(labels)}", 1)


for kind, labels in enumerate([
    ['Joint', 'Joint', 'Joint 1', 'Joint', 'joint', 'Joint 2', 'Joint 1'],
    ['A:B', 'A:C:B', 'B', 'A/B', 'A\\B', 'A|B', '  A  ', '', ''],
    ['J', 'J', 'J', 'J', 'J'],
    ['X', 'X', 'X 1', 'X', 'X 3', 'X 1', 'X 1 1'],
    ['Z10', 'Z2', 'A', 'a', 'b', 'B', 'X1', 'X01'],
    ['X', 'X 1', 'X', 'X 1', 'X', 'X 1'],
    ['J', 'J', 'J', 'J 1', 'J 1', 'J 1'],
    ['Z', 'A', 'Z', 'Z 1', 'Arm', 'Body', 'Tip', 'Rig'],
]):
    text = siblings("Sample.fbx", labels)
    for strategy in range(4):
        name = f"NodeNames{kind}{strategy}"
        (root / f"{name}.fbx").write_text(text)
        (root / f"{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 74cd00000000000000000000000000{kind}{strategy}
ModelImporter:
  serializedVersion: 22200
  meshes:
    sortHierarchyByName: {int(strategy<2)}
    nodeNameCollisionStrategy: {strategy%2}
""")

# The animated bone follows the two new siblings in connection order.
(root / "NamedMotion.fbx").write_text(siblings("Animated.fbx", ["Arm", "Arm 1"]))
