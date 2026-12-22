#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-bundle.XXXXXXXX")
echo "Bundle project and log: $work"
p="$work/project"
mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
cp editor/BundleBuilder.cs checks/{RoomFixture,BundleSmoke,BundleCapture}.cs checks/BundleCompatibility/{Snapshot,Comparison}.cs "$p/Assets/Editor/"
printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0"}}' > "$p/Packages/manifest.json"
dotnet run -c Release --project samples -- "$work/sample.ulac"
dotnet run -c Release --project checks/BundleCompatibility -- "$work"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -buildTarget Linux64 -logFile "$work/editor.log" -executeMethod BundleSmoke.Run
grep -F "UNILACRUM_BUNDLE_OK $version" "$work/editor.log"
echo "Report: $work/compatibility.json"
