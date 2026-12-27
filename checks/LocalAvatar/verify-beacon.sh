#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# != 0 ]]; then
    echo "Usage: $0" >&2
    exit 2
fi
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project sdk
# Verify only the self-authored sample produced here. Do not accept a bundle path.
bash checks/LocalAvatar/prepare-beacon.sh "$project/BeaconRig.ulac"
bash checks/LocalAvatar/write-beacon.sh "$project/BeaconRig.ulac" "$project"
cp checks/LocalAvatar/VerifyBeacon.cs "$project/Assets/Editor/"
import_local_avatar_sdk
run_local_avatar_editor -logFile "$project/verify.log" -quit -executeMethod VerifyBeacon.Run
grep -F 'BEACON_SHADER' "$project/verify.log"
grep -F 'BEACON_DIRECT_OK' "$project/verify.log"
