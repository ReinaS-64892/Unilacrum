# SPDX-License-Identifier: AGPL-3.0-or-later
from pathlib import Path
import sys
root = Path(sys.argv[1])
models = ["Sample", "Multi", "Colored", "Deformed", "KeepQuad1", "Multi", "Sample", "Sample",
          "FlexJoined", "FlexJoined"]
for i, source in enumerate(models):
    path = root / f"MeshFlags{i}.fbx"
    text = (root / (source + ".fbx")).read_text()
    if i == 8:
        # Force a lightmap seam on a skinned edge with shared control vertices.
        text = text.replace("0,100,0,100,100,0,0,100,0", "0,100,0,100,100,200,0,100,0")
    path.write_text(text)
    path.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 944e000000000000000000000000000{i}
ModelImporter:
  serializedVersion: 22200
  animations:
    isReadable: {i % 2}
  meshes:
    indexFormat: {i % 3}
    generateSecondaryUV: {int(i < 5 or i >= 8)}
    keepQuads: {int(i == 4)}
    meshCompression: {int(i == 5) * 3}
""")
