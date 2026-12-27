# SPDX-License-Identifier: AGPL-3.0-or-later
"""Exercise every signed permutation with nonzero translation and nonuniform scale."""
from itertools import permutations, product
from pathlib import Path
import re
import sys

root = Path(sys.argv[1])


def write(name, source, axes):
    data = (root / f"{source}.fbx").read_text()
    for prefix, value in zip(("Coord", "Up", "Front"), axes):
        for suffix, number in (("", abs(value) - 1), ("Sign", 1 if value > 0 else -1)):
            field = f'{prefix}Axis{suffix}'
            data, count = re.subn(rf'(P: "{field}", "int", "Integer", "",)-?\d+', rf'\g<1>{number}', data)
            assert count == 1
    data = data.replace('"A",0,100,0', '''"A",100,200,300
            P: "Lcl Rotation", "Lcl Rotation", "", "A",10,20,30
            P: "Lcl Scaling", "Lcl Scaling", "", "A",2,3,4''')
    data = data.replace('"A",0,400,0', '"A",200,400,500')
    (root / f"{name}.fbx").write_text(data)


for order in permutations((1, 2, 3)):
    for signs in product((1, -1), repeat=3):
        axes = [a * s for a, s in zip(order, signs)]
        write("Basis_" + "_".join(map(str, axes)), "Sample", axes)
write("Basis_Multi", "MultiRoot", (1, 3, -2))

# Reuse the same hierarchy and vertices with baking enabled.
bases = sorted(root.glob("Basis_*.fbx"))
for i, base in enumerate(bases + [root / "Colored.fbx"]):
    baked = root / ("Baked_" + base.name)
    baked.write_bytes(base.read_bytes())
    (root / (baked.name + ".meta")).write_text(f"""fileFormatVersion: 2
guid: 736acbb1ee0d460386e67d28{i:08x}
ModelImporter:
  serializedVersion: 22200
  meshes:
    bakeAxisConversion: 1
""")
