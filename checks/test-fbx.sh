#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-fbx.XXXXXXXX")
echo "FBX fixtures: $work"
p="$work/project"
mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{"com.unity.modules.animation":"1.0.0"}}' > "$p/Packages/manifest.json"
python3 checks/FbxFixtures/create.py "$p/Assets"
python3 checks/FbxFixtures/binary.py "$p/Assets/Binary.fbx"
cp checks/FbxFixtures/FbxProbe.cs "$p/Assets/Editor/"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -logFile "$work/editor.log" -executeMethod FbxProbe.Dump
dotnet build src/Unilacrum.Cli -c Release
cli=src/Unilacrum.Cli/bin/Release/net10.0/unilacrum-cli.dll
python3 checks/FbxFixtures/check.py "$p" "$cli"
# Import both with Unity metadata and directly from a fresh FBX.
python3 checks/FbxFixtures/colored.py "$p/Assets/Sample.fbx" "$p/Assets/Colored.fbx"
python3 checks/FbxFixtures/multi.py "$p/Assets/Colored.fbx" "$p/Assets/Multi.fbx"
for name in Sample Binary Colored Multi; do
    mkdir "$p/Assets/Embedded$name"
    dotnet "$cli" fbx-to-scene "$p/Assets/$name.fbx" "$work/$name.ulac"
    dotnet "$cli" scene-to-yaml "$work/$name.ulac" "$p/Assets/Embedded$name/$name.prefab"
done
dotnet "$cli" flatten-prefab "$p" Assets/Container.prefab "$p/Assets/Flat.prefab"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -logFile "$work/verify.log" -executeMethod FbxProbe.Verify
grep -E 'FBX_COMPARE|probe verified' "$work/verify.log"
