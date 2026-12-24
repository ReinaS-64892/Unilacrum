#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
target=${1:-Linux64}
case "$target" in
    Linux64) expected=StandaloneLinux64 ;;
    Win64) expected=StandaloneWindows64 ;;
    *) echo "Usage: $0 [Linux64|Win64] [ufbx]" >&2; exit 2 ;;
esac
case "${2:-}" in
    "") ;;
    ufbx) bash native/ufbx/build.sh ;;
    *) echo "Usage: $0 [Linux64|Win64] [ufbx]" >&2; exit 2 ;;
esac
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
if [[ ${2:-} == ufbx ]]; then
    cp checks/FbxFixtures/Stand.fbx{,.meta} "$p/Assets/"
    LD_LIBRARY_PATH="$PWD/native/ufbx/bin${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" \
        dotnet run -c Release --project src/Unilacrum.Cli -- model-to-scene \
        "$p/Assets/Stand.fbx" "$work/input.ulac" --backend ufbx
fi
dotnet run -c Release --project checks/BundleCompatibility -- "$work" "$expected"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -buildTarget "$target" -logFile "$work/editor.log" -executeMethod BundleSmoke.Run
grep -F "UNILACRUM_BUNDLE_OK $version" "$work/editor.log"
grep -F "\"target\": \"$expected\"" "$work/compatibility.json"
echo "Report: $work/compatibility.json"
if [[ ${2:-} == ufbx ]]; then
    grep -F '"expected": "unity-fbx"' "$work/compatibility.json" >/dev/null
fi
