#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# != 0 && $# != 2 ]]; then
    echo "Usage: $0 [BeaconRig.ulac OUTPUT_DIRECTORY]" >&2
    exit 2
fi
if [[ $# == 2 ]]; then
    input=$(realpath -e -- "$1")
    out=$(realpath -m -- "$2")
else
    input=dist/local-avatar/BeaconRig.ulac
    out=dist/local-avatar/Avatars
fi
cd "$(dirname "$0")/../.."
if [[ ! -s $input ]]; then
    echo "Missing $input. Run checks/LocalAvatar/prepare-beacon.sh first." >&2
    exit 1
fi
name=UnilacrumBeaconDirect.vrca
source checks/LocalAvatar/publish.sh
publish_local_avatar
