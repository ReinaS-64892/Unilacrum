#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# != 2 || $1 != *.ulac || ! -s $1 || -z $2 ]]; then
    echo "Usage: $0 built.ulac OUTPUT_DIRECTORY" >&2
    exit 2
fi
umask 077
input=$(realpath -e -- "$1")
out=$(realpath -m -- "$2")
cd "$(dirname "$0")/../.."
name=UnilacrumAvatarDirect.vrca
source checks/LocalAvatar/publish.sh
publish_local_avatar --captured
