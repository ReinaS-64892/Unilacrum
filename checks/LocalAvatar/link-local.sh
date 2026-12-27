#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
target="$root/dist/local-avatar/Avatars"
dir="$HOME/.local/share/Steam/steamapps/compatdata/438100/pfx/drive_c/users/steamuser/AppData/LocalLow/VRChat/VRChat/Avatars"
backup="$dir.before-unilacrum"
if [[ -L $dir && $dir -ef $target ]]; then echo "Already linked"; exit 0; fi
if [[ ! -d $dir || -L $dir || -e $backup || -L $backup ]]; then
    echo "Check Avatars and its backup before linking." >&2
    exit 1
fi
mkdir -p "$target"
mv -nT "$dir" "$backup"
if ! ln -sT "$target" "$dir"; then
    mv -nT "$backup" "$dir"
    exit 1
fi
echo "Linked $dir to $target"
