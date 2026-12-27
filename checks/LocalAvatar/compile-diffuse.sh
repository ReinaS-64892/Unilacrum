#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Produce the standalone D3D11 profile without an Editor or an existing package.
set -euo pipefail
umask 077
if [[ $# != 1 || $1 != *.ulac ]]; then
    echo "Usage: $0 OUTPUT.ulac" >&2
    exit 2
fi
out=$(realpath -m -- "$1")
cd "$(dirname "$0")/../.."
stage=$(mktemp -d "${TMPDIR:-/tmp}/ulac-shader.XXXXXXXX")
trap 'rm -rf -- "$stage"' EXIT
awk '/HLSLPROGRAM/{emit=1;next} /ENDHLSL/{exit} emit && !/#pragma/' \
    checks/LocalAvatar/AvatarDiffuse.shader > "$stage/AvatarDiffuse.hlsl"
x86_64-w64-mingw32-gcc -std=c11 -Wall -Wextra -O2 checks/LocalAvatar/CompileDiffuse.c \
    -o "$stage/CompileDiffuse.exe" -ld3dcompiler_47 -ldxguid
(
    cd "$stage"
    export WINEPREFIX="$PWD/prefix" WINEDEBUG=-all WINEDLLOVERRIDES='mscoree,mshtml='
    export DISPLAY= WAYLAND_DISPLAY=
    wine CompileDiffuse.exe
    wineserver -w
)
dotnet run -c Release --project checks/LocalAvatar/Writer -- --pack-diffuse "$stage" "$out"
echo "Avatar shader: $out"
