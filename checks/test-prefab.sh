#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-prefab.XXXXXXXX")
echo "Prefab fixtures and logs: $work"
for project in source restored; do
    p="$work/$project"
    mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
    cp checks/UnilacrumProbe.cs "$p/Assets/"
    cp checks/PrefabSmoke.cs "$p/Assets/Editor/"
    printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
    echo '{"dependencies":{}}' > "$p/Packages/manifest.json"
done
run_unity() {
    UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
        "$data/../Unity" -batchmode -nographics -quit -projectPath "$work/$1" \
        -logFile "$work/$1.log" -executeMethod "PrefabSmoke.$2"
}
run_unity source Create
src="$work/source/Assets"
dest="$work/restored/Assets"
cp "$src/UnilacrumProbe.cs.meta" "$dest/"
dotnet build src/Unilacrum.Cli -c Release
cli=src/Unilacrum.Cli/bin/Release/net10.0/unilacrum-cli.dll
for asset in Base.prefab Variant.prefab Nested.prefab Layout.unity; do
    options=(--preserve-guid)
    if [[ $asset == Base.prefab ]]; then options+=(--allow-loss); fi
    dotnet "$cli" yaml-to-scene "$src/$asset" "$work/$asset.ulac" "${options[@]}"
    dotnet "$cli" scene-to-yaml "$work/$asset.ulac" "$dest/$asset"
    diff <(grep '^guid:' "$src/$asset.meta") <(grep '^guid:' "$dest/$asset.meta")
done
run_unity restored Check
grep -F "UNILACRUM_PREFAB_OK $version" "$work/restored.log"
