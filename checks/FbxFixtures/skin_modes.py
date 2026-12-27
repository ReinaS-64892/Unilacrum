# SPDX-License-Identifier: AGPL-3.0-or-later
"""Vary the FBX skinning method while preserving clusters and the blend shape."""
from pathlib import Path
import re
import sys

root = Path(sys.argv[1])
source = (root / "Deformed.fbx").read_text()
marker = 'SkinningType: "Linear"'
assert source.count(marker) == 1
for mode in ("Rigid", "DualQuaternion", "Blend"):
    settings = f'SkinningType: "{mode}"'
    if mode == "Blend":
        settings += """
        Indexes: *3 {
            a: 0,1,2
        }
        BlendWeights: *3 {
            a: 0,0.75,1
        }"""
    (root / f"Skin{mode}.fbx").write_text(source.replace(marker, settings))

# Keep object declaration order fixed while reversing skin connections.
skin = source[source.index("    Deformer: 910"):source.index("    Deformer: 911")]
extra = skin.replace("910,", "960,").replace("::Body", "::Other")
link = '    C: "OO",910,98765'
for split in (False, True):
    text = source
    objects = extra
    if split:
        text = text.replace('"OO",912,910', '"OO",912,960')
    else:
        clusters = source[source.index("    Deformer: 911"):source.index("    Deformer: 912")]
        objects += clusters.replace("911,", "961,").replace("a: 0,1", "a: 0,2").replace("a: 1,0.5", "a: 1,1")
        text = text.replace(link, link + '\n    C: "OO",961,960\n    C: "OO",2,961')
    count = 1 if split else 2
    text = text.replace("Count: 15", f"Count: {15 + count}").replace("Count: 5", f"Count: {5 + count}")
    text = text.replace("}\nConnections:", objects + "}\nConnections:")
    for reverse in (False, True):
        links = [link, link.replace("910", "960")]
        if reverse:
            links.reverse()
        name = ("SkinSplit" if split else "SkinOverlap") + ("Reverse" if reverse else "")
        ids = re.findall(r"^    \w+: (\d+),", text, re.MULTILINE)
        assert len(ids) == len(set(ids)), f"Duplicate object ID in {name}"
        (root / f"{name}.fbx").write_text(text.replace(link, "\n".join(links)))
