# SPDX-License-Identifier: AGPL-3.0-or-later
from pathlib import Path
import sys

root = Path(sys.argv[1])
sample = (root / "Sample.fbx").read_text()
for i, polygon in enumerate(["0,-2,1,-3", "-1,-2,-3", "0,1,-3,1,-2", "0,1,-3,-2",
                             "0,0,-1", "0,1,-2", "0,1,-1", "", "0,1,-3,0,0,-1",
                             "0,1,-3", "0,1,-3", "0,1,2,-3", "0,1,2,-1", "0,1,0,-3", "0,1,2,-2", "0,0,1,-3", "0,1,1,-3"]):
    text = sample.replace("PolygonVertexIndex: *3", f"PolygonVertexIndex: *{len(polygon.split(',')) if polygon else 0}")
    text = text.replace("a: 0,1,-3", "a: " + polygon)
    if i in (9, 10):
        text = text.replace("100,0,0,0,100,0", "100,0,0,200,0,0" if i == 9 else "100,0,0,100,0,0")
    (root / f"Primitive{i}.fbx").write_text(text)
