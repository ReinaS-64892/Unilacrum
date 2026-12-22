"""Static lights with nontrivial local rotation and alternating shadow settings."""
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
    objects = f'''    Model: {100+k}, "Model::Lamp{k}", "Light" {{
        Version: 232
        Properties70:  {{
            P: "Lcl Rotation", "Lcl Rotation", "", "A",10,20,30
            P: "DefaultAttributeIndex", "int", "Integer", "",0
        }}
    }}
    NodeAttribute: {200+k}, "NodeAttribute::Lamp{k}", "Light" {{
        TypeFlags: "Light"
        Properties70:  {{
            P: "LightType", "enum", "", "",{k}
            P: "Color", "Color", "", "A",0.25,0.5,0.75
            P: "Intensity", "Number", "", "A",175
            P: "InnerAngle", "Number", "", "A",15
            P: "OuterAngle", "Number", "", "A",48
            P: "FarAttenuationEnd", "Number", "", "A",350
            P: "EnableFarAttenuation", "bool", "", "",1
            P: "CastShadows", "bool", "", "",{k%2}
        }}
    }}
'''
    if k == 5:
        objects = "".join(line for line in objects.splitlines(keepends=True) if "DefaultAttributeIndex" not in line)
    if k == 0:
        objects = "".join(line for line in objects.splitlines(keepends=True)
                          if "Attenuation" not in line and "OuterAngle" not in line)
    marker = '}\nConnections:  {\n'
    data = data.replace(marker, objects + marker + f'    C: "OO",{100+k},1\n    C: "OO",{200+k},{100+k}\n')
(root / "Lamp.fbx").write_text(data)
