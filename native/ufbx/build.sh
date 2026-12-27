#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Build the optional Linux backend independently of the .NET projects.
set -euo pipefail
cd "$(dirname "$0")"
revision=29903ab594e6c569e41ec1bf683aff23a5356116
mkdir -p obj bin
src=${UFBX_SOURCE:-"$PWD/obj/$revision"}
if [[ -z ${UFBX_SOURCE:-} ]]; then
    mkdir -p "$src"
    for file in ufbx.c ufbx.h LICENSE; do
        if [[ ! -f "$src/$file" ]]; then
            curl -fsSL "https://raw.githubusercontent.com/ufbx/ufbx/$revision/$file" -o "$src/$file.tmp"
            mv "$src/$file.tmp" "$src/$file"
        fi
    done
fi
(cd "$src" && sha256sum -c - <<'HASH'
fec0fc4fc19b5448bda73107a55ad3a64f84a05db87137f00d1cb06e77216f97  ufbx.c
8143498efaf5d79b78366e1c5017cf6a43302b0d3f80837d051530571ba9ce65  ufbx.h
0dd48ebadf52273c736256325c8f078c03c8bb4facee22a4122de0ad3f615391  LICENSE
HASH
)
cp "$src/LICENSE" bin/ufbx-LICENSE
mikk_revision=3e895b49d05ea07e4c2133156cfa94369e19e409
mikk=${MIKKTSPACE_SOURCE:-"$PWD/obj/$mikk_revision"}
if [[ -z ${MIKKTSPACE_SOURCE:-} ]]; then
    mkdir -p "$mikk"
    for file in mikktspace.c mikktspace.h; do
        if [[ ! -f "$mikk/$file" ]]; then
            curl -fsSL "https://raw.githubusercontent.com/mmikk/MikkTSpace/$mikk_revision/$file" -o "$mikk/$file.tmp"
            mv "$mikk/$file.tmp" "$mikk/$file"
        fi
    done
fi
(cd "$mikk" && sha256sum -c - <<'HASH'
de87e74107df766ce68108801262bd8d53899414236b59810509a8fc2a51e288  mikktspace.c
17fc433894f24c73753d548086cc4d8c5c0379f4a6edfb98b5da243e4f0bc3d0  mikktspace.h
HASH
)
sed -n '4,22p' "$mikk/mikktspace.h" > bin/mikktspace-LICENSE
"${CC:-cc}" -std=c11 -O2 -fPIC -fvisibility=hidden -shared -DNDEBUG -I"$src" -I"$mikk" \
    bridge.c skin.c tangents.c "$mikk/mikktspace.c" "$src/ufbx.c" -lm -o bin/libunilacrum_ufbx.so
