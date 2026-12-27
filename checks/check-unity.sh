#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
project=$(mktemp -d "${TMPDIR:-/tmp}/unilacrum-check.XXXXXXXX")
echo "Unity test project and log: $project"
mkdir -p "$project"/{Assets,Packages,ProjectSettings}
printf 'm_EditorVersion: %s\n' "$version" > "$project/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{}}' > "$project/Packages/manifest.json"
dotnet run --project samples -c Release -- "$project/room.ulac"
dotnet build unity -c Release -p:UnityManaged="$data/Managed/UnityEngine"
out=unity/bin/Release/netstandard2.1
cp "$out"/{Unilacrum.Exchange,Unilacrum.Unity.Runtime,Google.Protobuf,System.Runtime.CompilerServices.Unsafe}.dll \
    checks/{UnilacrumLoader,UnitySmoke}.cs "$project/Assets/"
UPM_CACHE_ROOT="$project/upm" XDG_CACHE_HOME="$project/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$project" \
    -logFile "$project/editor.log" -executeMethod UnitySmoke.Run
grep -F "UNILACRUM_SMOKE_OK $version" "$project/editor.log"
