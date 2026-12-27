#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-yaml.XXXXXXXX")
echo "YAML fixtures and logs: $work"
dotnet build src/Unilacrum.Cli -c Release
cli=src/Unilacrum.Cli/bin/Release/net10.0/unilacrum-cli.dll
mkdir "$work/bytes" "$work/messages"
for project in source restored; do
    p="$work/$project"
    mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
    cp checks/{ReportFixture,YamlFixture}.cs "$p/Assets/Editor/"
    printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
    echo '{"dependencies":{}}' > "$p/Packages/manifest.json"
done
run_unity() {
    UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
        "$data/../Unity" -batchmode -nographics -quit -projectPath "$work/$1" \
        -logFile "$work/$1.log" -executeMethod "YamlFixture.$2"
}
run_unity source Create
cp "$work/source/ids.txt" "$work/restored/"
for file in "$work"/source/Assets/*.{mat,prefab,unity,asset,meta}; do
    name=$(basename "$file")
    dotnet "$cli" yaml-to-pb "$file" "$work/messages/$name.pb"
    dotnet "$cli" pb-to-yaml "$work/messages/$name.pb" "$work/bytes/$name"
    cmp "$file" "$work/bytes/$name"
    dotnet "$cli" yaml-to-pb "$file" "$work/messages/$name.tree.pb" --structured
    dotnet "$cli" pb-to-yaml "$work/messages/$name.tree.pb" "$work/restored/Assets/$name"
done
run_unity restored Check
grep -F "UNILACRUM_YAML_OK $version" "$work/restored.log"

# Regenerate the entire source fixture through the project archive too.
dotnet run -c Release --project checks/ProjectRoundTrip -- run "$work/source" "$work/project-check" --model
# The oracle is external test data, outside Assets, Packages and ProjectSettings.
cp "$work/source/ids.txt" "$work/project-check/private/Restored/"
run_unity project-check/private/Restored Check
grep -F "UNILACRUM_YAML_OK $version" "$work/project-check/private/Restored.log"
