# SPDX-License-Identifier: AGPL-3.0-or-later
"""Distinguish FBX color layer selection using a magenta second layer."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
text = (root / "Colored.fbx").read_text()
start = text.index("        LayerElementColor: 0")
end = text.index("        LayerElementMaterial: 0")
second = text[start:end].replace("LayerElementColor: 0", "LayerElementColor: 1")
second = second.replace('"Colors"', '"OtherColors"')
second = second.replace("1,0,0,1,0,1,0,1,0,0,1,1", "1,0,1,1,1,0,1,1,1,0,1,1")
text = text[:end] + second + text[end:]
marker = "    }\n    Model:"
text = text.replace(marker, '''        Layer: 1 {
            Version: 100
            LayerElement: {
                Type: "LayerElementColor"
                TypedIndex: 1
            }
        }
''' + marker, 1)
(root / "Layers.fbx").write_text(text)
