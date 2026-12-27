# SPDX-License-Identifier: AGPL-3.0-or-later
"""Interleave material slots on four faces sharing one edge."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
multi = (root / "Multi.fbx").read_text()
header = multi[:multi.index("        Vertices:")]
footer = multi[multi.index("    Model: 1,"):]
for index, (order, slots) in enumerate([("ABCD", "0100"), ("ACDB", "0110"),
                                         ("ABCD", "1011"), ("ACDB", "1001")]):
    base = root / f"CalcNormalEdge{order}30.fbx"
    source = base.read_text()
    geometry = source[source.index("        Vertices:"):source.index("    Model: 1,")]
    geometry = geometry.replace("        Layer: 0 {", """        LayerElementMaterial: 0 {
            Version: 101
            Name: ""
            MappingInformationType: "ByPolygon"
            ReferenceInformationType: "IndexToDirect"
            Materials: *4 {
                a: """ + ",".join(slots) + """
            }
        }
        Layer: 0 {""").replace('                Type: "LayerElementNormal"', '''                Type: "LayerElementMaterial"
                TypedIndex: 0
            }
            LayerElement: {
                Type: "LayerElementNormal"''')
    model = root / f"CalcNormalSlots{order}{slots}.fbx"
    model.write_text(header + geometry + footer)
    meta = base.with_suffix(".fbx.meta").read_text()
    model.with_suffix(".fbx.meta").write_text(meta.replace("94aa", f"93a{index}", 1))
