#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# -gt 1 || ( $# == 1 && $1 != *.ulac ) ]]; then
    echo "Usage: $0 [OUTPUT.ulac]" >&2
    exit 2
fi
if [[ $# == 1 ]]; then
    destination=$(realpath -ms -- "$1")
else
    destination=dist/local-avatar/BeaconRig.ulac
fi
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project plain
add_local_avatar_runtime
cp checks/LocalAvatar/Beacon.shader "$project/Assets/"
cp editor/SerializedObjectCapture.cs checks/LocalAvatar/{BeaconRig,LocalAvatarShader,LocalShaderCapture}.cs "$project/Assets/Editor/"
run_local_avatar_editor -logFile "$project/capture.log" -quit -executeMethod BeaconRig.Capture
test -s "$project/BeaconRig.ulac"
mkdir -p -- "$(dirname "$destination")"
temp=$(mktemp "$destination.XXXXXXXX")
trap 'if [[ -f $temp ]]; then unlink "$temp"; fi' EXIT
cp -- "$project/BeaconRig.ulac" "$temp"
mv -fT -- "$temp" "$destination"
echo "Beacon scene: $destination"
