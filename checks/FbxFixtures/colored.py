# SPDX-License-Identifier: AGPL-3.0-or-later
"""Add a single opaque Lambert material to the synthetic Sample triangle."""
from pathlib import Path
import sys

source, output = map(Path, sys.argv[1:])
text = source.read_text()
text = text.replace("    Count: 3", "    Count: 4", 1)
text = text.replace('    ObjectType: "Geometry"', '''    ObjectType: "Material" {
        Count: 1
    }
    ObjectType: "Geometry"''')
text = text.replace("Objects:  {", '''Objects:  {
    Material: 900, "Material::Coral", "" {
        Version: 102
        ShadingModel: "lambert"
        MultiLayer: 0
        Properties70:  {
            P: "DiffuseColor", "Color", "", "A",1,0.25,0.125
            P: "DiffuseFactor", "Number", "", "A",1
        }
    }''')
text = text.replace("        GeometryVersion: 124", '''        GeometryVersion: 124
        LayerElementNormal: 0 {
            Version: 101
            Name: ""
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "Direct"
            Normals: *9 {
                a: 0,0,1,0,0,1,0,0,1
            }
        }
        LayerElementUV: 0 {
            Version: 101
            Name: "UVMap"
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "IndexToDirect"
            UV: *6 {
                a: 0,0,1,0,0,1
            }
            UVIndex: *3 {
                a: 0,1,2
            }
        }
        LayerElementColor: 0 {
            Version: 101
            Name: "Colors"
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "Direct"
            Colors: *12 {
                a: 1,0,0,1,0,1,0,1,0,0,1,1
            }
        }
        LayerElementMaterial: 0 {
            Version: 101
            Name: ""
            MappingInformationType: "AllSame"
            ReferenceInformationType: "IndexToDirect"
            Materials: *1 {
                a: 0
            }
        }
        Layer: 0 {
            Version: 100
            LayerElement: {
                Type: "LayerElementNormal"
                TypedIndex: 0
            }
            LayerElement: {
                Type: "LayerElementUV"
                TypedIndex: 0
            }
            LayerElement: {
                Type: "LayerElementColor"
                TypedIndex: 0
            }
            LayerElement: {
                Type: "LayerElementMaterial"
                TypedIndex: 0
            }
        }''')
text = text.replace("Connections:  {", 'Connections:  {\n    C: "OO",900,4')
output.write_text(text)
