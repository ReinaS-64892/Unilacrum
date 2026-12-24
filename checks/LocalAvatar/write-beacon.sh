#!/usr/bin/env bash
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
mkdir -p -- "$out"
name=UnilacrumBeaconDirect.vrca
stage=$(mktemp -d "$out/.beacon.XXXXXXXX")
trap 'if [[ -f $stage/output.tmp ]]; then unlink "$stage/output.tmp"; fi; rmdir "$stage"' EXIT
dotnet run -c Release --project checks/LocalAvatar/Writer -- \
    "$input" checks/LocalAvatar/beacon.json "$stage/output.tmp"
test -s "$stage/output.tmp"
mv -fT -- "$stage/output.tmp" "$out/$name"
echo "Local Test file: $out/$name"
