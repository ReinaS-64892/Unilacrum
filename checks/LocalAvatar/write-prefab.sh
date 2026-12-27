#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Standalone Win64 Local Test export from a single prefab and its project assets.
set -euo pipefail
umask 077
if [[ $# -lt 3 || $2 != *.prefab || $3 != *.vrca || -e $3 ]]; then
    echo "Usage: $0 ASSETS INPUT.prefab NEW_OUTPUT.vrca [--playback] [--liltoon]" >&2
    exit 2
fi
assets=$(realpath -e -- "$1")
prefab=$(realpath -e -- "$2")
out=$(realpath -m -- "$3")
shift 3
liltoon=false
for flag in "$@"; do
    case "$flag" in
        --playback) ;;
        --liltoon) liltoon=true ;;
        *) echo "Unknown option: $flag" >&2; exit 2 ;;
    esac
done
cd "$(dirname "$0")/../.."
export LD_LIBRARY_PATH="$PWD/native/ufbx/bin${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
stage=$(mktemp -d "${TMPDIR:-/tmp}/ulac-prefab.XXXXXXXX")
trap 'rm -rf -- "$stage"' EXIT
dotnet run -c Release --project src/Unilacrum.Cli -- avatar-geometry \
    "$assets" "$prefab" "$stage/scene.ulac" --humanoid "$@"
if "$liltoon"; then
    profile=(--compiled)
else
    bash checks/LocalAvatar/compile-diffuse.sh "$stage/shader.ulac"
    profile=(--humanoid "$stage/shader.ulac")
fi
dotnet run -c Release --project checks/LocalAvatar/Writer -- "${profile[@]}" \
    "$stage/scene.ulac" checks/LocalAvatar/local-test.json "$out"
echo "Local Test file: $out"
