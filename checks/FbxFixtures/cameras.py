# SPDX-License-Identifier: AGPL-3.0-or-later
"""Synthetic camera projection and aperture settings."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
data = (root / "Sample.fbx").read_text()
data = data.replace("Count: 3", "Count: 18").replace("Count: 4", "Count: 10")
data = data.replace('    ObjectType: "Model"', '''    ObjectType: "NodeAttribute" {
        Count: 6
    }
    ObjectType: "Model"''')
for k in range(6):
    objects = f'''    Model: {100+k}, "Model::Cam{k}", "Camera" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Rotation", "Lcl Rotation", "", "A",10,20,30
            P: "DefaultAttributeIndex", "int", "Integer", "",0
        }}
    }}
    NodeAttribute: {200+k}, "NodeAttribute::Cam{k}", "Camera" {{
        TypeFlags: "Camera"
        Properties70:  {{
            P: "AspectWidth", "double", "Number", "",1920
            P: "AspectHeight", "double", "Number", "",1080
            P: "InterestPosition", "Vector", "", "A",0,0,20
            P: "Position", "Vector", "", "A",0,0,5
            P: "AspectRatioMode", "enum", "", "",2
            P: "CameraProjectionType", "enum", "", "",{int(k == 1)}
            P: "NearPlane", "double", "Number", "",23
            P: "FarPlane", "double", "Number", "",34567
            P: "OrthoZoom", "double", "Number", "",8
            P: "GateFit", "enum", "", "",{k+1}
            P: "FocusDistance", "double", "Number", "",321
            P: "FilmWidth", "double", "Number", "",1.5
            P: "FilmHeight", "double", "Number", "",0.8
            P: "FilmOffsetX", "Number", "", "A",0.15
            P: "FilmOffsetY", "Number", "", "A",0.04
            P: "ApertureMode", "enum", "", "",{max(0,3-k)}
            P: "FocalLength", "Number", "", "A",60
            P: "FieldOfView", "Number", "", "A",55
            P: "FieldOfViewX", "FieldOfViewX", "", "A",62
            P: "FieldOfViewY", "FieldOfViewY", "", "A",38
        }}
    }}
'''
    if k == 5:
        objects = "".join(line for line in objects.splitlines(keepends=True) if "DefaultAttributeIndex" not in line)
    if k == 4:
        objects = objects[:objects.index('            P: "AspectWidth"')] + "        }\n    }\n"
    marker = '}\nConnections:  {\n'
    data = data.replace(marker, objects + marker + f'    C: "OO",{100+k},1\n    C: "OO",{200+k},{100+k}\n')
(root / "Cam.fbx").write_text(data)
(root / "SimpleCam.fbx").write_text(data)
(root / "SimpleCam.fbx.meta").write_text("""fileFormatVersion: 2
guid: 46af78b414644221b007b32554caf21d
ModelImporter:
  serializedVersion: 22200
  meshes:
    importPhysicalCameras: 0
""")

# ModelImporter corrects clipping planes in Unity units after model scaling.
for index, (name, near, far, focal, fov, focus) in enumerate([
        ("Reverse", 500, 10, 1, 170, 12), ("Close", 23, 23.1, 60, 60, 321),
        ("Negative", -10, -20, 10, 0, 0), ("Small", 0.9, 100, 60, 60, 1),
        ("Tiny", 0.05, 0.1, 0.05, 179.5, 0.01), ("Wide", 0, 0, 0.1, 185, 321),
        ("Zero", 0, 0, 0, 0, 0), ("NegLens", 1, 50, -10, -10, -10)]):
    text = data
    for prop, before, after in [("NearPlane", 23, near), ("FarPlane", 34567, far),
                                 ("FocalLength", 60, focal), ("FieldOfView", 55, fov),
                                 ("FocusDistance", 321, focus)]:
        prefix = f'P: "{prop}", ' + ('"Number", "", "A",' if prop in ("FocalLength", "FieldOfView")
                                    else '"double", "Number", "",')
        assert text.count(prefix + str(before) + "\n") == 5
        text = text.replace(prefix + str(before) + "\n", prefix + str(after) + "\n")
    (root / f"CamLimit{name}.fbx").write_text(text)
    (root / f"CamLimitSimple{name}.fbx").write_text(text)
    (root / f"CamLimitSimple{name}.fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 46af78b414644221b007b32554caf22{index}
ModelImporter:
  serializedVersion: 22200
  meshes:
    importPhysicalCameras: 0
""")
