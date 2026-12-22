"""Shared edge with continuous UVs, then a seam at one endpoint."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
source = (root / "Sample.fbx").read_text()
start = source.index("        Vertices:")
end = source.index("    Model:", start)
geometry = """        Vertices: *12 {
            a: 0,0,0,100,0,0,0,100,0,100,100,0
        }
        PolygonVertexIndex: *6 {
            a: 0,1,-3,2,1,-4
        }
        GeometryVersion: 124
        LayerElementNormal: 0 {
            Version: 101
            Name: ""
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "Direct"
            Normals: *18 {
                a: 0,0,1,0,0,1,0,0,1,0,0,1,0,0,1,0,0,1
            }
        }
        LayerElementUV: 0 {
            Version: 101
            Name: "UVMap"
            MappingInformationType: "ByPolygonVertex"
            ReferenceInformationType: "IndexToDirect"
            UV: *10 {
                a: 0,0,1,0,0,1,1,1,0.25,1
            }
            UVIndex: *6 {
                a: 0,1,2,2,1,3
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
        }
    }
"""
(root / "Weld.fbx").write_text(source[:start] + geometry + source[end:])
(root / "Seam.fbx").write_text(source[:start] + geometry.replace("0,1,2,2,1,3", "0,1,2,4,1,3") + source[end:])
