# SPDX-License-Identifier: AGPL-3.0-or-later
"""Camera target, explicit up vector and roll, plus non-camera controls."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
for i, base in enumerate(["Cam", "Lamp", "Cam", "Lamp", "Cam", "MotionCam", "RollMotion", "RollMotion", "TargetMotion"]):
    text = (root / f"{base}.fbx").read_text().replace('"A",0,200,0', '"A",300,200,100')
    links = '    C: "OP",2,4,"LookAtProperty"\n    C: "OP",4,3,"LookAtProperty"\n'
    for k in range(5):
        links += f'    C: "OP",2,{100+k},"LookAtProperty"\n'
        if k % 2 or i == 7:
            links += f'    C: "OP",4,{100+k},"UpVectorProperty"\n'
    if base != "Lamp":
        links += '    C: "OP",4,105,"UpVectorProperty"\n'
    text = text.replace('            P: "AspectWidth"',
                        '            P: "Roll", "Roll", "", "A",37\n            P: "AspectWidth"')
    marker = 'Connections:  {\n'
    (root / f"Aimed{i}.fbx").write_text(text.replace(marker, marker + links))
    if i in (2, 3, 4):
        (root / f"Aimed{i}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 11cd000000000000000000000000022{i}
ModelImporter:
  serializedVersion: 22200
  meshes:
    importCameras: {int(i != 2)}
    importLights: {int(i != 3)}
  animations:
    importConstraints: {int(i == 4)}
""")
