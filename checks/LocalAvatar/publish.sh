#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Publish only a complete build, on the same filesystem as the watched directory.
publish_local_avatar() (
    mkdir -p -- "$out"
    stage=$(mktemp -d "$out/.avatar.XXXXXXXX")
    trap 'if [[ -f $stage/output.tmp ]]; then unlink "$stage/output.tmp"; fi; rmdir "$stage"' EXIT
    dotnet run -c Release --project checks/LocalAvatar/Writer -- "$@" \
        "$input" checks/LocalAvatar/local-test.json "$stage/output.tmp"
    test -s "$stage/output.tmp"
    mv -fT -- "$stage/output.tmp" "$out/$name"
    echo "Local Test file: $out/$name"
)
