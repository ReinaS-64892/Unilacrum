#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# != 1 || $1 != *.ulac ]]; then
    echo "Usage: $0 OUTPUT.ulac" >&2
    exit 2
fi
destination=$(realpath -ms -- "$1")
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project plain
add_local_avatar_runtime
cp checks/LocalAvatar/AvatarDiffuse.shader "$project/Assets/"
cp editor/SerializedObjectCapture.cs checks/LocalAvatar/{LocalAvatarShader,LocalShaderCapture}.cs "$project/Assets/Editor/"
run_local_avatar_editor -logFile "$project/shader.log" -quit -executeMethod LocalAvatarShader.Prepare
test -s "$project/AvatarShader.ulac"
mkdir -p -- "$(dirname "$destination")"
temp=$(mktemp "$destination.XXXXXXXX")
trap 'if [[ -f $temp ]]; then unlink "$temp"; fi' EXIT
cp -- "$project/AvatarShader.ulac" "$temp"
mv -fT -- "$temp" "$destination"
echo "Avatar shader: $destination"
