#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# != 1 ]]; then
    echo "Usage: $0 --sample | INPUT.ulac" >&2
    exit 2
fi
input=$1
if [[ $input != --sample ]]; then input=$(realpath -e -- "$input"); fi
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project sdk
add_local_avatar_runtime
if [[ $input == --sample ]]; then
    export ULAC_SAMPLE=1
else
    export ULAC_SAMPLE=0
    cp -- "$input" "$project/avatar.ulac"
fi
cp checks/LocalAvatar/LocalAvatar.cs "$project/Assets/Editor/"
# Finish SDK configuration before starting an asynchronous build.
import_local_avatar_sdk
run_local_avatar_editor -logFile "$project/editor.log" -executeMethod LocalAvatar.Run
if [[ $input == --sample ]]; then grep -F 'UNILACRUM_BEACON_VERIFIED' "$project/editor.log"; fi
grep -F 'UNILACRUM_LOCAL_OK' "$project/editor.log"
test -s "$project/avatar.vrca"
echo "Local Test file: $project/avatar.vrca"
