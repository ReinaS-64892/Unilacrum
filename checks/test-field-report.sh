#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-field-report.XXXXXXXX")
p="$work/project"
mkdir -p "$p"/{Assets,Packages,ProjectSettings}
cat > "$p/Assets/PrivateProbe.cs" <<'CS'
public class PrivateProbe : UnityEngine.MonoBehaviour {
    public UnknownDependency unknown;
    public Row[] rows;
}
[System.Serializable] public class Row { public int count; }
CS
echo "guid: 123456789012345678901234567890ab" > "$p/Assets/PrivateProbe.cs.meta"
python3 - "$p/Assets/Input.prefab" <<'PY'
import pathlib, sys
pathlib.Path(sys.argv[1]).write_text("""%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!1 &1
GameObject:
  m_Component:
  - component: {fileID: 2}
  - component: {fileID: 3}
  m_Name: Fixture
--- !u!4 &2
Transform:
  m_GameObject: {fileID: 1}
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalPosition: {x: 0, y: 0, z: 0}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_Children: []
  m_Father: {fileID: 0}
--- !u!114 &3
MonoBehaviour:
  m_GameObject: {fileID: 1}
  m_Script: {fileID: 11500000, guid: 123456789012345678901234567890ab, type: 3}
  rows:
""" + "  - {count: 1, legacyKey: secretValue}\n" * 1001 + "  unknown: secretValue\n")
PY
dotnet run -c Release --project checks/TypeReport -- "$p" "$work/results" --scenes
python3 - "$work/results" <<'PY'
import json, pathlib, sys
p = pathlib.Path(sys.argv[1])
raw = (p / 'share/report.json').read_text()
for secret in ('legacyKey', 'PrivateProbe', 'UnknownDependency', 'secretValue', '123456789012345678901234567890ab'):
    assert secret not in raw
scene = json.loads(raw)['SceneChecks']
assert scene['VerifiedDocuments'] == 1 and not scene['Failures'], scene
issues = (p / 'private/unknown-fields.json').read_text()
assert 'secretValue' not in issues
nested, direct = json.loads(issues)
assert nested['Owner'] == 'Row' and nested['Field'] == 'legacyKey' and nested['Nested']
assert nested['Count'] == scene['Totals']['NestedFields']['UnknownField'] == 1001
assert direct['Type'] == 'UnknownDependency' and not direct['Nested']
assert direct['Count'] == scene['Totals']['Fields']['UnknownType'] == 1
PY
