# SPDX-License-Identifier: AGPL-3.0-or-later
"""Two triangles in different material slots and multiple distinct UV sets."""
from pathlib import Path
import sys

source, output = map(Path, sys.argv[1:3])
text = source.read_text()
start = text.index("    Geometry: ")
end = text.index("    Model: ", start)
text = text[:start] + '''    Material: 901, "Material::Mint", "" {
        Version: 102
        ShadingModel: "lambert"
        Properties70:  {
            P: "DiffuseColor", "Color", "", "A",0.125,1,0.25
            P: "DiffuseFactor", "Number", "", "A",1
        }
    }
    Geometry: 98765, "Geometry::Pair", "Mesh" {
        Vertices: *18 {
            a: 0,0,0,100,0,0,0,100,0,200,0,0,300,0,0,200,100,0
        }
        PolygonVertexIndex: *6 {
            a: 0,1,-3,3,4,-6
        }
        GeometryVersion: 124
        LayerElementMaterial: 0 {
            Version: 101
            Name: ""
            MappingInformationType: "ByPolygon"
            ReferenceInformationType: "IndexToDirect"
            Materials: *2 {
                a: 1,0
            }
        }
''' + text[end:]
layers = ""
for i in range(int(sys.argv[3]) if len(sys.argv) > 3 else 8):
    u = i / 16
    layer = f'''        LayerElementUV: {i} {{
            Version: 101
            Name: "UV{i}"
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "IndexToDirect"
            UV: *12 {{
                a: {u},0,1,0,{u},1,0,{u},1,{u},0,1
            }}
            UVIndex: *6 {{
                a: 0,1,2,3,4,5
            }}
        }}
'''
    text = text.replace("    Model: 1,", layer + "    Model: 1,", 1)
    layers += f'''        Layer: {i} {{
            Version: 100
            LayerElement: {{
                Type: "LayerElementUV"
                TypedIndex: {i}
            }}
'''
    if i == 0:
        layers += '''            LayerElement: {
                Type: "LayerElementMaterial"
                TypedIndex: 0
            }
'''
    layers += "        }\n"
text = text.replace("    Model: 1,", layers + "    }\n    Model: 1,", 1)
text = text.replace('C: "OO",900,4', 'C: "OO",900,4\n    C: "OO",901,4')
text = text.replace('ObjectType: "Material" {\n        Count: 1', 'ObjectType: "Material" {\n        Count: 2')
output.write_text(text)
