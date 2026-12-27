#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Compile only staged lilToon jobs. No Unity installation or Editor project.
set -euo pipefail
umask 077
if [[ $# != 2 || ! -f $1/0.hlsl || ! $2 =~ ^[1-9][0-9]*$ ]]; then
    echo "Usage: $0 JOB_DIRECTORY COUNT" >&2
    exit 2
fi
here=$(dirname "$(realpath -- "$0")")
root=$(realpath -e -- "$1")
cd "$root"
revision=97d44605eefebf7f1a761d8ef40e05beb8a18d42
if [[ -n ${ULAC_BUILTIN_SHADERS:-} ]]; then
    mkdir -p Shaders
    cp -R -- "$ULAC_BUILTIN_SHADERS/Shaders/CGIncludes" Shaders/
    cp -- "$ULAC_BUILTIN_SHADERS/license.txt" license.txt
else
    curl -fsSL --retry 2 "https://codeload.github.com/chsxf/unity-built-in-shaders/tar.gz/$revision" -o includes.tar.gz
    echo '50675b263435ac714c42c492bf237ca902c3bf1042cd90bd5b4ef21ba94b4c2e  includes.tar.gz' | sha256sum -c -
    tar -xzf includes.tar.gz --strip-components=1 --wildcards '*/Shaders/CGIncludes/*' '*/license.txt'
fi
{
    cat license.txt
    echo
    cat liltoon-license.txt
    if [[ -f liltoon-notices.md ]]; then
        echo
        cat liltoon-notices.md
    fi
    if [[ -f "VRC Light Volumes/license.txt" ]]; then
        echo
        cat "VRC Light Volumes/license.txt"
    fi
} > licenses.txt
# Wine's builtin compiler does not implement all the HLSL used by lilToon.
# Use a standalone x64 D3DCompiler, never an Editor DLL.
dll=${ULAC_D3DCOMPILER:-"${XDG_CACHE_HOME:-$HOME/.cache}/winetricks/d3dcompiler_47/d3dcompiler_47.dll"}
if [[ -f $dll ]]; then
    cp -- "$dll" d3dcompiler_47.dll
elif [[ ${ULAC_FETCH_D3DCOMPILER:-0} == 1 && -z ${ULAC_D3DCOMPILER:-} ]]; then
    curl -fsSL --retry 2 https://raw.githubusercontent.com/mozilla/fxc2/master/dll/d3dcompiler_47.dll -o d3dcompiler_47.dll
    echo '4432bbd1a390874f3f0a503d45cc48d346abc3a8c0213c289f4b615bf0ee84f3  d3dcompiler_47.dll' | sha256sum -c -
else
    echo "Set ULAC_D3DCOMPILER to a standalone x64 D3DCompiler_47 DLL or ULAC_FETCH_D3DCOMPILER=1." >&2
    exit 1
fi
x86_64-w64-mingw32-gcc -std=c11 -Wall -Wextra -Wno-unused-parameter -O2 "$here/Compile.c" \
    -o compile.exe -ld3dcompiler_47 -ldxguid
export WINEPREFIX="$root/wine" WINEDEBUG=-all WINEDLLOVERRIDES='mscoree,mshtml=;d3dcompiler_47=n'
export DISPLAY= WAYLAND_DISPLAY=
trap 'wineserver -w' EXIT
wine compile.exe "$2"
