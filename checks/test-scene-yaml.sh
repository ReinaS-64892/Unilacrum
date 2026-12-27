#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-scene-yaml.XXXXXXXX")
echo "Scene conversion projects and logs: $work"
dotnet build src/Unilacrum.Cli -c Release
cli=src/Unilacrum.Cli/bin/Release/net10.0/unilacrum-cli.dll
for project in source restored; do
    p="$work/$project"
    mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
    cp checks/UnilacrumProbe.cs "$p/Assets/"
    cp checks/{ReportFixture,YamlFixture,RoomFixture,SceneYamlSmoke}.cs "$p/Assets/Editor/"
    printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
    echo '{"dependencies":{}}' > "$p/Packages/manifest.json"
done
run_unity() {
    UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
        "$data/../Unity" -batchmode -nographics -quit -projectPath "$work/$1" \
        -logFile "$work/$1.log" -executeMethod "SceneYamlSmoke.$2"
}
run_unity source Create
src="$work/source/Assets"
dest="$work/restored/Assets"
cp "$src/UnilacrumProbe.cs.meta" "$src"/{Color.mat,Triangle.asset}{,.meta} "$dest/"
dotnet "$cli" yaml-to-scene "$src/Settings.unity" "$work/settings.ulac"
dotnet "$cli" scene-to-yaml "$work/settings.ulac" "$dest/Settings.unity"
dotnet "$cli" yaml-to-scene "$src/Hierarchy.unity" "$work/hierarchy.ulac"
dotnet "$cli" scene-to-yaml "$work/hierarchy.ulac" "$dest/Root.prefab" --omit-settings
dotnet "$cli" scene-to-yaml "$work/hierarchy.ulac" "$dest/Hierarchy.unity"
dotnet "$cli" yaml-to-scene "$src/Bridge.prefab" "$work/bridge.ulac"
dotnet "$cli" scene-to-yaml "$work/bridge.ulac" "$dest/Bridge.unity"

dotnet run -c Release --project samples -- "$work/sample.ulac"
dotnet "$cli" scene-to-yaml "$work/sample.ulac" "$dest/Room.prefab"
dotnet "$cli" yaml-to-scene "$dest/Room.prefab" "$work/room.ulac"
dotnet "$cli" scene-to-yaml "$work/room.ulac" "$dest/Room.unity"
run_unity restored Run
grep -F "UNILACRUM_SCENE_YAML_OK $version" "$work/restored.log"
