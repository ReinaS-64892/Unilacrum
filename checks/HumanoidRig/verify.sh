#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# != 0 && ( $# != 1 || $1 != --diffuse ) ]]; then
    echo "Usage: $0 [--diffuse]" >&2
    exit 2
fi
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project plain
add_local_avatar_runtime
cp checks/HumanoidRig/VerifyRig.cs "$project/Assets/Editor/"
if [[ $# == 1 ]]; then
    bash checks/LocalAvatar/compile-diffuse.sh "$project/AvatarShader.ulac"
fi
dotnet run --project checks/HumanoidRig -- "$project"
run_local_avatar_editor -logFile "$project/verify.log" -quit -executeMethod VerifyRig.Run
grep -E 'RIG_MOTION|DIFFUSE_MATERIAL_OK|HUMANOID_RIG_OK' "$project/verify.log"
if [[ $# == 1 ]]; then grep -qF DIFFUSE_MATERIAL_OK "$project/verify.log"; fi
grep -qF HUMANOID_RIG_OK "$project/verify.log"
