#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Sourced by the Local Test checks from the repository root.
# Each check owns a disposable project and keeps Editor output away from VRChat.
create_local_avatar_project() {
    local profile=$1
    local data=${UnityData:-"$HOME/Unity/Hub/Editor/6000.0.67f1/Editor/Data"}
    if [[ $profile == sdk ]]; then
        : "${VRC_PACKAGES:?Set VRC_PACKAGES to the Packages directory containing the VRChat SDK}"
    fi
    project=$(mktemp -d "${TMPDIR:-/tmp}/ulac-local.XXXXXXXX")
    echo "Unity project: $project"
    mkdir -p "$project"/{Assets/Editor,Packages,ProjectSettings,data,config/unity3d}
    printf 'm_EditorVersion: 6000.0.67f1\n' > "$project/ProjectSettings/ProjectVersion.txt"
    if [[ $profile == sdk ]]; then
        python3 - "$project" "$data" "$VRC_PACKAGES" <<'PY'
import json
from pathlib import Path
import sys

project, data, packages = map(Path, sys.argv[1:])
builtins = data / 'Resources/PackageManager/BuiltInPackages'
deps = {d.name: '1.0.0' for d in builtins.glob('com.unity.modules.*') if d.is_dir()}
for name in ('com.vrchat.base', 'com.vrchat.avatars'):
    sdk = (packages / name).resolve()
    deps[name] = 'file:' + str(sdk)
    deps.update(json.loads((sdk / 'package.json').read_text()).get('dependencies', {}))
(project / 'Packages/manifest.json').write_text(json.dumps(dict(dependencies=deps)))
PY
    else
        echo '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.animation":"1.0.0"}}' > "$project/Packages/manifest.json"
    fi
    ln -s "${XDG_CONFIG_HOME:-$HOME/.config}/unity3d/Unity" "$project/config/unity3d/Unity"
    unity=(timeout 600 "$data/../Unity" -batchmode -nographics -buildTarget Win64 -projectPath "$project")
}

add_local_avatar_runtime() {
    local data=${UnityData:-"$HOME/Unity/Hub/Editor/6000.0.67f1/Editor/Data"}
    dotnet build unity -c Release -p:UnityManaged="$data/Managed/UnityEngine"
    cp unity/bin/Release/netstandard2.1/{Unilacrum.Exchange,Unilacrum.Unity.Runtime,Google.Protobuf,System.Runtime.CompilerServices.Unsafe}.dll "$project/Assets/"
    cp checks/LocalAvatar/BeaconSample.cs "$project/Assets/Editor/"
}

run_local_avatar_editor() {
    XDG_DATA_HOME="$project/data" XDG_CONFIG_HOME="$project/config" \
        UPM_CACHE_ROOT="$project/upm" XDG_CACHE_HOME="$project/cache" "${unity[@]}" "$@"
}

import_local_avatar_sdk() {
    cp checks/LocalAvatar/LocalAvatarProject.cs "$project/Assets/Editor/"
    run_local_avatar_editor -logFile "$project/import.log" -quit -executeMethod LocalAvatarProject.Configure
}
