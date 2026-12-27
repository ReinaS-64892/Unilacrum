#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
if [[ $# == 0 || ( $# == 1 && $1 == --direct ) ]]; then
    name=UnilacrumBeacon
    if [[ $# == 1 ]]; then name=Avatars/UnilacrumBeaconDirect; fi
    root=$(cd "$(dirname "$0")/../.." && pwd)
    set -- "$root/dist/local-avatar/$name.vrca" \
        "$HOME/.local/share/Steam/steamapps/compatdata/438100/pfx/drive_c/users/steamuser/AppData/LocalLow/VRChat/VRChat/Avatars"
fi
if [[ $# != 2 || $1 != *.vrca || ! -s $1 || ! -d $2 ]]; then
    echo "Usage: $0 [--direct or FILE.vrca EXISTING_AVATARS_DIRECTORY]" >&2
    exit 2
fi
# Publish a complete file without replacing an existing local avatar.
file="$2/${1##*/}"
if [[ $1 -ef $file ]]; then
    echo "Already installed at $file"
    exit 0
fi
temp=$(mktemp "$2/.ulac.XXXXXXXX")
trap 'unlink "$temp"' EXIT
if [[ -f $1.licenses.txt ]]; then
    cp -- "$1.licenses.txt" "$temp"
    ln -T -- "$temp" "$file.licenses.txt" || cmp -s -- "$temp" "$file.licenses.txt"
    unlink "$temp"
    temp=$(mktemp "$2/.ulac.XXXXXXXX")
fi
cp -- "$1" "$temp"
ln -T -- "$temp" "$file"
echo "Local avatar installed at $file"
