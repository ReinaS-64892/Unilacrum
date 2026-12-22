#!/usr/bin/env bash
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
"${CC:-cc}" -std=c11 -O2 -fPIC -fvisibility=hidden -shared -I"$src" bridge.c skin.c "$src/ufbx.c" -lm -o bin/libunilacrum_ufbx.so
