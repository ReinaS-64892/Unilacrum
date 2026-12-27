#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Build a trusted fixture using the public editor API. Verify the report and source tree.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/unilacrum-fixture.XXXXXXXX")
echo "Fixture and report: $work"
src="$work/project"
mkdir -p "$src"/{Assets/Editor,Packages,ProjectSettings}
cp checks/ReportFixture.cs "$src/Assets/Editor/"
printf 'm_EditorVersion: %s\n' "$version" > "$src/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{}}' > "$src/Packages/manifest.json"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$src" \
    -logFile "$work/create.log" -executeMethod ReportFixture.Create

fingerprint() {
    (cd "$src" && find Assets Packages ProjectSettings -type f -print0 | sort -z | xargs -0 sha256sum)
}
fingerprint > "$work/before"
dotnet run -c Release --project checks/YamlReport -- "$src" "$work/yaml.json"
python3 checks/verify-yaml.py "$src/ids.txt" "$work/yaml.json"
code=0
bash checks/check-project.sh --trusted "$src" "$work/report" || code=$?
test "$code" = 1
fingerprint > "$work/after"
diff -u "$work/before" "$work/after"
grep -F '|Assets/Hierarchy.unity|matched|2|0|' "$work/report/report.md"
grep -F '|Assets/Partial.prefab|partial|2|1|/0: unsupported component UnityEngine.MeshFilter|' "$work/report/report.md"
grep -F '|Assets/Color.mat|unityOnly|' "$work/report/report.md"
grep -F '|Assets/Editor/ReportFixture.cs|skipped|' "$work/report/report.md"
grep -F '"actualEditor": "'"$version"'"' "$work/report/report.json"
