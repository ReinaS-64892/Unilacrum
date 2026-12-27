# SPDX-License-Identifier: AGPL-3.0-or-later
"""Static FBX visibility on a mesh or its parent, with and without inheritance."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
for name, owner, value in [
    ("Hidden", 400, 0), ("Parent", 100, 0), ("Independent", 100, 0),
    ("Ignored", 400, 0), ("Fraction", 400, 0.1), ("Skin", 400, 0),
    ("OnlySkin", 400, 0), ("OnlyShape", 400, 0),
]:
    source = "Deformed" if name in ("Skin", "OnlySkin", "OnlyShape") else "Sample"
    text = (root / f"{source}.fbx").read_text()
    marker = f'P: "Lcl Translation", "Lcl Translation", "", "A",0,{owner},0'
    assert text.count(marker) == 1
    text = text.replace(marker, marker + f'\n            P: "Visibility", "Visibility", "", "A",{value}')
    if name == "OnlySkin":
        text = text.replace('    C: "OO",931,98765\n', "")
    if name == "OnlyShape":
        text = text.replace('    C: "OO",910,98765\n', "")
    if name == "Independent":
        marker = 'P: "Lcl Translation", "Lcl Translation", "", "A",0,400,0'
        text = text.replace(marker, marker + '\n            P: "Visibility Inheritance", "Visibility Inheritance", "", "",0')
    (root / f"Visibility{name}.fbx").write_text(text)

(root / "VisibilityIgnored.fbx.meta").write_text("""fileFormatVersion: 2
guid: 88888888888888888888888888888888
ModelImporter:
  serializedVersion: 22200
  meshes:
    importVisibility: 0
""")
