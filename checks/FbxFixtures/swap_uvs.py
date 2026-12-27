# SPDX-License-Identifier: AGPL-3.0-or-later
"""Swap the first two UV sets, including the zero- and one-set cases."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
for i, name in enumerate(("Sample", "Colored", "Multi")):
    text = (root / f"{name}.fbx").read_text()
    if name == "Multi":
        # Exchange U and V in UV1 to expose both the direction and handedness.
        original = "0.0625,0,1,0,0.0625,1,0,0.0625,1,0.0625,0,1"
        assert text.count(original) == 1
        text = text.replace(original, "0,0,0,1,1,0,0,0,0,1,1,0")
    (root / f"Swap{name}.fbx").write_text(text)
    (root / f"Swap{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 7{i:031d}
ModelImporter:
  serializedVersion: 22200
  meshes:
    swapUVChannels: 1
""")
