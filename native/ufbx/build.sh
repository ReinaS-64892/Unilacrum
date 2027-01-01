#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Build the optional FBX backend independently of the .NET projects.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p bin
src=${UFBX_SOURCE:-"$PWD/upstream"}
mikk=${MIKKTSPACE_SOURCE:-"$PWD/MikkTSpace"}
if [[ ! -f "$src/ufbx.c" || ! -f "$mikk/mikktspace.c" ]]; then
    echo "Initialize native/ufbx/upstream and native/ufbx/MikkTSpace with git submodule update --init." >&2
    exit 1
fi
# macOS ships shasum, so checksum verification needs no Homebrew packages.
sha256=(sha256sum)
if [[ $OSTYPE == darwin* ]]; then sha256=(shasum -a 256); fi
(cd "$src" && "${sha256[@]}" -c - <<'HASH'
fec0fc4fc19b5448bda73107a55ad3a64f84a05db87137f00d1cb06e77216f97  ufbx.c
8143498efaf5d79b78366e1c5017cf6a43302b0d3f80837d051530571ba9ce65  ufbx.h
0dd48ebadf52273c736256325c8f078c03c8bb4facee22a4122de0ad3f615391  LICENSE
HASH
)
cp "$src/LICENSE" bin/ufbx-LICENSE
(cd "$mikk" && "${sha256[@]}" -c - <<'HASH'
de87e74107df766ce68108801262bd8d53899414236b59810509a8fc2a51e288  mikktspace.c
17fc433894f24c73753d548086cc4d8c5c0379f4a6edfb98b5da243e4f0bc3d0  mikktspace.h
HASH
)
sed -n '4,22p' "$mikk/mikktspace.h" > bin/mikktspace-LICENSE
# Use the same Visual Studio target as Assimp, independent of the shell architecture.
if [[ -n ${ULAC_WINDOWS_ARCH:-} ]]; then
    build="obj/$ULAC_WINDOWS_ARCH"
    cmake -S . -B "$build" -A "$ULAC_WINDOWS_ARCH" \
        -DUFBX_SOURCE="$(cygpath -m "$src")" -DMIKKTSPACE_SOURCE="$(cygpath -m "$mikk")"
    cmake --build "$build" --config Release --parallel "${JOBS:-4}"
    cp "$build/Release/unilacrum_ufbx.dll" bin/
    exit 0
fi
compiler=("${CC:-cc}")
if [[ -n ${ULAC_MACOS_ARCH:-} ]]; then compiler+=(-arch "$ULAC_MACOS_ARCH"); fi
"${compiler[@]}" -std=c11 -O2 -fPIC -fvisibility=hidden -shared -DNDEBUG -I"$src" -I"$mikk" \
    bridge.c skin.c tangents.c "$mikk/mikktspace.c" "$src/ufbx.c" -lm -o bin/libunilacrum_ufbx.so
