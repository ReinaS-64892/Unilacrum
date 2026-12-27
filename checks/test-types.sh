#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-types.XXXXXXXX")
echo "Type analysis fixtures: $work"
p="$work/project"
mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{"com.unity.modules.animation":"1.0.0"}}' > "$p/Packages/manifest.json"
# Exercise SDK discovery with our own two-component fixture, never a downloaded SDK.
sdk="$p/Packages/com.vrchat.avatars"
mkdir -p "$sdk/Runtime/VRCSDK/Plugins"
echo '{"name":"com.vrchat.avatars","version":"0.0.1","displayName":"Synthetic binding test"}' > "$sdk/package.json"
dotnet build checks/TypeFixtures -c Release -p:UnityManaged="$data/Managed/UnityEngine" -p:AssemblyName=VRCSDK3A -o "$work/plugin"
mkdir -p "$p/Assets/Lamps" "$p/Packages/org.example.marker"
echo '{"name":"org.example.marker","version":"1.4.0","displayName":"Marker"}' > "$p/Packages/org.example.marker/package.json"
cat > "$p/Assets/Lamps/Lamps.asmdef" <<'JSON'
{
    "name":"Lamps",
    "versionDefines":[
        {"name":"org.example.marker","expression":"[1.4.0,2.0.0)","define":"HAS_MARKER"},
        {"name":"org.example.marker","expression":"(1.4.0,2.0.0)","define":"TOO_NEW"},
        {"name":"Unity","expression":"2022.3","define":"EDITOR_VERSION_OK"}
    ],
    "defineConstraints":["HAS_MARKER","!TOO_NEW"]
}
JSON
cp "$work/plugin/VRCSDK3A.dll" "$sdk/Runtime/VRCSDK/Plugins/"
cp checks/TypeFixtures/SourceLamp.cs "$p/Assets/Lamps/"
cp checks/TypeFixtures/TypeSmoke.cs "$p/Assets/Editor/"
package=io.github.reinas-64892.unilacrum.unity
ln -s "$PWD/packages/$package" "$p/Packages/$package"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -logFile "$work/editor.log" -executeMethod TypeSmoke.Create
test -f "$p/Library/ScriptAssemblies/Unilacrum.ScriptBindings.Editor.dll"
test ! -e "$p/Library/ScriptAssemblies/Unilacrum.VRChat.Editor.dll"
# Include the external editor package in the restored project as ordinary files.
dotnet run -c Release --project checks/ProjectRoundTrip -- run "$p" "$work/check" --scenes \
    --links follow --link-root "$PWD/packages/$package"
restored="$work/check/private/Restored"
test ! -L "$restored/Packages/$package"
test -f "$restored/Packages/$package/Editor/ScriptBindings.cs"
dotnet run -c Release --project checks/TypeReport -- "$p" "$work/types" --scenes --vrchat-sdk \
    --scripts "$work/check/private/scripts.json" --bindings "$p/bindings.json" --bindings "$p/source-bindings.json"
dotnet run -c Release --no-build --project checks/TypeReport -- "$p" "$work/source-only" --scenes \
    --scripts "$work/check/private/scripts.json"
dotnet run -c Release --no-build --project checks/TypeReport -- "$p" "$work/unbound" --vrchat-sdk \
    --scripts "$work/check/private/scripts.json"
python3 - "$work" <<'PY'
from pathlib import Path
import json, sys
work = Path(sys.argv[1])
source_only = json.loads((work / "source-only/share/report.json").read_text())
assert sum(m["Status"] == "PluginNotSelected" for m in source_only["ScriptMatches"]) == 2
assert source_only["SceneChecks"]["Totals"]["Resolved"] == 0
assert source_only["SceneChecks"]["VerifiedDocuments"] == 3
unbound = json.loads((work / "unbound/share/report.json").read_text())
assert sum(m["Status"] == "NeedsBinding" for m in unbound["ScriptMatches"]) == 2
assert unbound["MetadataComponents"] == 2
private = work / "types/private"
types = json.loads((private / "schema.json").read_text())["Components"]
fields = sorted(t["Name"] + "." + f["Name"] for t in types for f in t["Fields"])
expected = sorted((work / "project/fields.txt").read_text().splitlines())
assert "SourceLamp.conditionalSecret" in expected, expected
assert fields == expected and len(types) == 3, (fields, expected)
matches = json.loads((private / "matches.json").read_text())
assert len(matches) == 3 and all(m["Status"] == "Binding" for m in matches), matches
raw = (work / "types/share/report.json").read_text()
summary = json.loads(raw)
check = summary["SceneChecks"]
assert check["Files"] == check["VerifiedFiles"] == 1 and check["VerifiedDocuments"] == 3, check
assert check["Totals"]["Resolved"] == check["Totals"]["Instances"] == 3
assert check["Totals"]["Fields"] == {"Matched": len(fields)}, check
assert check["Totals"]["NestedFields"] == {"Matched": 4}, check
assert summary["PluginSources"] == {"VrchatSdk": 1}
assert summary["VersionDefineCount"] == 2
assert summary["MetadataComponents"] == 2 and summary["SourceComponents"] == 1
assert summary["FieldsWithFormerNames"] == 1
assert summary["FieldKinds"].get("Unknown", 0) == 0, summary
for value in ["Secret", "Lamp", "Demo", "VRCSDK3A", "com.vrchat.avatars", "Assets", "dll", "org.example.marker", "HAS_MARKER", str(work)]:
    assert value not in raw
scripts = json.loads((work / "check/private/scripts.json").read_text())
bindings = json.loads((work / "project/bindings.json").read_text())["Bindings"]
bindings += json.loads((work / "project/source-bindings.json").read_text())["Bindings"]
by_id = {(b["Guid"], b["FileId"]): (b["Assembly"], b["Name"]) for b in bindings}
for match in matches:
    script = scripts[match["Id"]]
    assert by_id[script["Guid"], script["FileId"]] == (match["Assembly"], match["Name"])
for script in bindings:
    assert script["Guid"] not in raw and str(script["FileId"]) not in raw
print("Unity and static analysis agree on", len(fields), "fields and", len(matches), "script identities.")
PY

dotnet run -c Release --project checks/BehaviourEdit -- "$work/types/private/scenes/F000001.ulac" "$work/edited.ulac"
dotnet run -c Release --project src/Unilacrum.Cli -- scene-to-yaml "$work/edited.ulac" "$work/Edited.prefab"
# Let Unity assign a fresh asset GUID to this second prefab.
cp "$work/Edited.prefab" "$restored/Assets/"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$restored" \
    -logFile "$work/verify.log" -executeMethod TypeSmoke.Verify
grep -qx passed "$restored/verified.txt"
echo "Unity reimported the edited script fields and preserved references."
