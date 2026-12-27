# SPDX-License-Identifier: AGPL-3.0-or-later
"""Compare the standalone parser to the public Unity API on ReportFixture assets."""
import json
import sys
from pathlib import Path

source, source_id, target, target_id = Path(sys.argv[1]).read_text().splitlines()
report = json.loads(Path(sys.argv[2]).read_text())
assert not report["Diagnostics"], report["Diagnostics"]
assets = {a["Path"]: a for a in report["Assets"]}
assert assets["Assets/Linked.prefab"]["Guid"] == source
assert assets["Assets/Color.mat"]["Guid"] == target
refs = report["References"]
material, = [r for r in refs if r["Source"] == "Assets/Linked.prefab"
             and r["PropertyPath"] == "$.MeshRenderer.m_Materials[0]"]
assert material["SourceFileId"] == source_id and material["Guid"] == target, material
assert material["FileId"] == target_id and material["Target"] == "Assets/Color.mat", material
assert material["Status"] == "Resolved" and material["TargetClassId"] == 21, material
assert any(r["Source"] == "Assets/Hierarchy.unity" and r["Target"] == r["Source"]
           and r["TargetClassId"] == 4 and r["Status"] == "Resolved" for r in refs)
assert any(r["Status"] == "BuiltIn" for r in refs)
print("Unity and Unilacrum agree:", source, source_id, "->", target, target_id)
