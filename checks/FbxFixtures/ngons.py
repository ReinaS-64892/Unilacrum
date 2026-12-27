# SPDX-License-Identifier: AGPL-3.0-or-later
"""Planar, concave, and warped FBX polygons."""
import math
from pathlib import Path
import sys

root = Path(sys.argv[1])
base = (root / "Sample.fbx").read_text()


def polygon(name, n, *, notch=None, axis=0, reverse=False, rotation=0, slope=0, bend=0):
    points = []
    for i in range(n):
        r = 25 if i == notch else 100
        angle = rotation + 2 * math.pi * i / n
        v = [round(r * math.cos(angle), 3), round(r * math.sin(angle), 3), 0]
        if slope:
            v[2] = round(slope * v[0] + 0.4 * v[1] + (bend if i == 1 else 0), 3)
        points.extend(v[-axis:] + v[:-axis])
    order = list(range(n))
    if reverse:
        order.reverse()
    order[-1] = -order[-1] - 1
    text = base.replace("Vertices: *9", f"Vertices: *{3*n}")
    text = text.replace("a: 0,0,0,100,0,0,0,100,0", "a: " + ",".join(map(str, points)))
    text = text.replace("PolygonVertexIndex: *3", f"PolygonVertexIndex: *{n}")
    text = text.replace("a: 0,1,-3", "a: " + ",".join(map(str, order)))
    (root / f"Ngon{name}.fbx").write_text(text)


for n in range(5, 10):
    polygon(f"{n}Round", n)
    polygon(f"{n}Notch", n, notch=2)

for axis in range(3):
    for rev in range(2):
        polygon(f"Axis{axis}_{rev}", 7, axis=axis, reverse=rev)

polygon("Large", 384)

# Move the inward corner across both ends of the sweep, avoiding equal X.
for n in (12, 20):
    for offset in (0, 1, 2, n // 2 - 1, n // 2, n - 1):
        polygon(f"Cut{n}_{offset}", n, notch=offset, rotation=0.04)

# Near the boundary between the XY and YZ projections, displace one corner.
for n in (5, 6):
    for slope in (99, 101):
        for bend in (-15, 15):
            polygon(f"Tilt{n}_{slope}_{bend}", n, rotation=0.13, slope=slope / 100, bend=bend)
