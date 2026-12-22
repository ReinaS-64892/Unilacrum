"""Planar FBX polygons with and without an inward corner."""
import math
from pathlib import Path
import sys

root = Path(sys.argv[1])
base = (root / "Sample.fbx").read_text()


def polygon(name, n, *, notch=False, axis=0, reverse=False):
    points = []
    for i in range(n):
        r = 25 if notch and i == 2 else 100
        angle = 2 * math.pi * i / n
        v = [round(r * math.cos(angle), 3), round(r * math.sin(angle), 3), 0]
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
    polygon(f"{n}Notch", n, notch=True)

for axis in range(3):
    for rev in range(2):
        polygon(f"Axis{axis}_{rev}", 7, axis=axis, reverse=rev)

polygon("Large", 384)
