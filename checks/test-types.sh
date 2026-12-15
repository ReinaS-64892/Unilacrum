#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-types.XXXXXXXX")
echo "Type analysis fixtures: $work"
p="$work/project"
mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{}}' > "$p/Packages/manifest.json"
dotnet build checks/TypeFixtures -c Release -p:UnityManaged="$data/Managed/UnityEngine"
cp checks/TypeFixtures/bin/Release/netstandard2.1/DemoPlugin.dll checks/TypeFixtures/SourceLamp.cs "$p/Assets/"
cp checks/TypeFixtures/{TypeSmoke,ScriptBindings}.cs "$p/Assets/Editor/"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -logFile "$work/editor.log" -executeMethod TypeSmoke.Create
dotnet run -c Release --project checks/ProjectRoundTrip -- run "$p" "$work/check" --scenes
dotnet run -c Release --project checks/TypeReport -- "$p" "$work/types" --dll Assets/DemoPlugin.dll \
    --scripts "$work/check/private/scripts.json" --bindings "$p/bindings.json"
dotnet run -c Release --no-build --project checks/TypeReport -- "$p" "$work/source-only" \
    --scripts "$work/check/private/scripts.json"
python3 - "$work" <<'PY'
from pathlib import Path
import json, sys
work = Path(sys.argv[1])
source_only = json.loads((work / "source-only/share/report.json").read_text())
assert sum(m["Status"] == "PluginNotSelected" for m in source_only["ScriptMatches"]) == 2
private = work / "types/private"
types = json.loads((private / "schema.json").read_text())["Components"]
fields = sorted(t["Name"] + "." + f["Name"] for t in types for f in t["Fields"])
expected = sorted((work / "project/fields.txt").read_text().splitlines())
assert fields == expected and len(types) == 3, (fields, expected)
matches = json.loads((private / "matches.json").read_text())
assert len(matches) == 3 and all(m["Status"] == "Binding" for m in matches), matches
raw = (work / "types/share/report.json").read_text()
summary = json.loads(raw)
assert summary["MetadataComponents"] == 2 and summary["SourceComponents"] == 1
assert summary["FieldsWithFormerNames"] == 1
assert summary["FieldKinds"].get("Unknown", 0) == 0, summary
for value in ["Secret", "Lamp", "Demo", "Assets", "dll", str(work)]:
    assert value not in raw
scripts = json.loads((work / "check/private/scripts.json").read_text())
bindings = json.loads((work / "project/bindings.json").read_text())["Bindings"]
by_id = {(b["Guid"], b["FileId"]): (b["Assembly"], b["Name"]) for b in bindings}
for match in matches:
    script = scripts[match["Id"]]
    assert by_id[script["Guid"], script["FileId"]] == (match["Assembly"], match["Name"])
for script in bindings:
    assert script["Guid"] not in raw and str(script["FileId"]) not in raw
print("Unity and static analysis agree on", len(fields), "fields and", len(matches), "script identities.")
PY
