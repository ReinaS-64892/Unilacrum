# SPDX-License-Identifier: AGPL-3.0-or-later
"""A rig whose camera and light components are excluded by ModelImporter."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
data = (root / "Sample.fbx").read_text()
data = data.replace("Count: 3", "Count: 10").replace("Count: 4", "Count: 6")
data = data.replace('    ObjectType: "Model"', '''    ObjectType: "NodeAttribute" {
        Count: 2
    }
    ObjectType: "Model"''')
for index, kind in enumerate(("Light", "Camera"), 5):
    objects = f'''    Model: {index}, "Model::Rig{kind}", "{kind}" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Translation", "Lcl Translation", "", "A",{index*100},200,300
            P: "Lcl Rotation", "Lcl Rotation", "", "A",10,20,30
        }}
    }}
    NodeAttribute: {index+10}, "NodeAttribute::{kind}", "{kind}" {{
        TypeFlags: "{kind}"
    }}
'''
    marker = '}\nConnections:  {\n'
    data = data.replace(marker, objects + marker + f'    C: "OO",{index},1\n    C: "OO",{index+10},{index}\n')
(root / "Disabled.fbx").write_text(data)
(root / "Disabled.fbx.meta").write_text("""fileFormatVersion: 2
guid: e3f61c25880c40c68bd4c3568b14c043
ModelImporter:
  serializedVersion: 22200
  meshes:
    importCameras: 0
    importLights: 0
""")
