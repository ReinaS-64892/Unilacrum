#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Only a self-authored sample and an in-memory account. No avatar is uploaded.
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
unset ULAC_CHECK_ONLY ULAC_WORKER_TEST ULAC_COMPARE_AVATAR ULAC_TEST_REBUILD ULAC_TEST_GENERATED ULAC_TEST_MINIMAL
if [[ $# -gt 1 || ( $# == 1 && ! $1 =~ ^--(failures|no-sdk|compare|rebuild|generated|minimal)$ ) ]]; then
    echo "Usage: $0 [--failures|--no-sdk|--compare|--rebuild|--generated|--minimal]" >&2
    exit 2
fi
export ULAC_SHADER_PROFILE=sample
source checks/LocalAvatar/project.sh
pkg=io.github.reinas-64892.unilacrum.unity
install_distribution() {
    local archive
    archive=$(UNILACRUM_DIST="$project" python3 packaging/pack-editor.py)
    python3 -m zipfile -e "$archive" "$project/Packages"
}
if [[ ${1:-} == --no-sdk ]]; then
    create_local_avatar_project minimal
    install_distribution
    cp checks/AvatarUpload/WithoutSdk.cs "$project/Assets/Editor/"
    run_local_avatar_editor -logFile "$project/without.log" -quit -executeMethod WithoutSdk.Check
    grep '^ULAC_UPLOAD_NO_SDK_OK' "$project/without.log"
    exit 0
fi
create_local_avatar_project sdk
unity+=(-job-worker-count 2)
if [[ ${1:-} =~ ^--(failures|rebuild|generated|minimal)$ ]]; then
    install_distribution
    if [[ $1 == --failures ]]; then
        cp checks/AvatarUpload/FailedWorker.cs "$project/Packages/$pkg/Tools~/VerifyUpload.cs"
    fi
else
    ln -s "$PWD/packages/$pkg" "$project/Packages/$pkg"
fi
mkdir -p "$project/Assets/Editor/Upload"
cp checks/AvatarUpload/{UploadSmoke.cs,GeneratedSample.cs,MinimalSample.cs,CompareBuild.cs,ScriptFields.cs,Test.asmref} "$project/Assets/Editor/Upload/"
cp checks/LocalAvatar/{AvatarDiffuse,AvatarLayers}.shader "$project/Assets/"
cp checks/LocalAvatar/{AudioSample,PlaybackSample,ControllerSample,DynamicsSample,ParticleSample,HumanoidSample,VerifyHumanoid}.cs "$project/Assets/Editor/Upload/"
if [[ ${1:-} == --generated ]]; then
    cp "$project/Packages/$pkg/Tools~/VerifyUpload.cs" checks/AvatarUpload/VerifierChecks.cs "$project/Assets/Editor/"
fi
import_local_avatar_sdk
test -s "$project/Library/ScriptAssemblies/Unilacrum.VRChat.Editor.dll"
if [[ ${1:-} == --minimal ]]; then
    export ULAC_TEST_MINIMAL=1
    for mode in Writer UnityProject UnityLoaded; do
        export ULAC_TEST_REBUILD="$mode"
        run_local_avatar_editor -logFile "$project/$mode.log" -executeMethod UploadSmoke.Run
        grep '^ULAC_PACKING prefab=5 dependencies=2 packed=8' "$project/$mode.log"
        grep '^ULAC_UNCOMPRESSED_IDENTICAL bytes=' "$project/$mode.log"
        grep '^ULAC_COMPRESSED_COMPARE ' "$project/$mode.log"
        grep '^ULAC_MINIMAL_COMPARE components=4 ' "$project/$mode.log"
        grep "^ULAC_MINIMAL_OK $mode offline=False" "$project/$mode.log"
    done
    export ULAC_TEST_REBUILD=Writer ULAC_CHECK_ONLY=1
    run_local_avatar_editor -logFile "$project/offline.log" -executeMethod UploadSmoke.Run
    grep '^ULAC_MINIMAL_OK Writer offline=True' "$project/offline.log"
    exit 0
fi
if [[ ${1:-} == --compare ]]; then
    run_local_avatar_editor -logFile "$project/create.log" -quit -executeMethod HumanoidSample.CreateComparison
    for sample in basic full; do
        export ULAC_COMPARE_AVATAR="$sample"
        run_local_avatar_editor -logFile "$project/$sample.log" -executeMethod UploadSmoke.Run
        grep "^ULAC_SCRIPT_REFRESH" "$project/$sample.log"
        grep -E '^ULAC_UNCOMPRESSED_(IDENTICAL|DIFFERENT) ' "$project/$sample.log"
        grep '^ULAC_COMPRESSED_COMPARE ' "$project/$sample.log"
        grep "^ULAC_AVATAR_COMPARE_OK $sample" "$project/$sample.log"
        echo "Comparison: $project/$sample.json"
        python3 - "$project/$sample.json" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as file:
    report = json.load(file)

def values(stage):
    fields = report[stage].copy()
    # The Editor already compared the names and container, including the per-build suffix.
    for key in ("stage", "bundleName", "container", "rootName"):
        del fields[key]
    for group in ("pipeline", "descriptor"):
        for item in fields.pop(group):
            key, value = item.split("=", 1)
            fields[group + "." + key] = value
    return fields

sdk, writer = values("sdkBundle"), values("writerBundle")
print(f"  Script properties compared: {sdk['scriptProperties']}")
for field in ("sdkChangesAfterPreprocess", "writerChangesAfterPreprocess", "differentScriptProperties"):
    print(f"  {field}  {len(report[field])}")
for key, value in sdk.items():
    if value != writer[key]:
        print(f"  {key}  SDK={value!r}  Writer={writer[key]!r}")
PY
    done
    exit 0
fi
if [[ ${1:-} == --generated ]]; then
    run_local_avatar_editor -logFile "$project/create.log" -quit -executeMethod VerifierChecks.Create
    grep '^ULAC_VERIFIER_CHECKS_OK' "$project/create.log"
    ! grep -q 'Instantiating a non-readable' "$project/create.log" || exit 1
else
    run_local_avatar_editor -logFile "$project/create.log" -quit -executeMethod HumanoidSample.Create
fi
if [[ ${1:-} == --rebuild || ${1:-} == --generated ]]; then
    if [[ $1 == --generated ]]; then export ULAC_TEST_GENERATED=1; fi
    for mode in UnityProject UnityLoaded; do
        export ULAC_TEST_REBUILD="$mode"
        unset ULAC_CHECK_ONLY
        run_local_avatar_editor -logFile "$project/$mode.log" -executeMethod UploadSmoke.Run
        grep "^ULAC_REBUILD_OK $mode" "$project/$mode.log"
        grep '^ULAC_UPLOAD_WORKFLOW_OK' "$project/$mode.log"
        if [[ $1 == --generated ]]; then
            grep '^ULAC_GENERATED_RELEASED' "$project/$mode.log"
            test "$(grep -c '^ULAC_UNUSED_BONE_OK' "$project/$mode.log")" == 2
            test -z "$(find "$project/Assets" \( -name '*.ulacverify*' -o -name 'Generated*.controller*' \) -print -quit)"
            continue
        fi
        export ULAC_CHECK_ONLY=1
        run_local_avatar_editor -logFile "$project/$mode-offline.log" -executeMethod UploadSmoke.Run
        grep '^ULAC_UPLOAD_OFFLINE_OK' "$project/$mode-offline.log"
        test -z "$(find "$project/Assets" -name '*.ulacverify*' -print -quit)"
    done
    exit 0
fi
if [[ ${1:-} == --failures ]]; then
    for fault in missing exit cancel; do
        export ULAC_WORKER_TEST="$fault"
        if [[ $fault == cancel ]]; then export ULAC_TEST_GENERATED=1; fi
        run_local_avatar_editor -logFile "$project/$fault.log" -executeMethod UploadSmoke.Run
        grep "^ULAC_UPLOAD_BLOCKED_$fault" "$project/$fault.log"
    done
    exit 0
fi
run_local_avatar_editor -logFile "$project/upload.log" -executeMethod UploadSmoke.Run
grep '^ULAC_UPLOAD_WORKFLOW_OK' "$project/upload.log"
export ULAC_CHECK_ONLY=1
run_local_avatar_editor -logFile "$project/offline.log" -executeMethod UploadSmoke.Run
grep '^ULAC_UPLOAD_OFFLINE_OK' "$project/offline.log"
