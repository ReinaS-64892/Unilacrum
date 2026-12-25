#!/usr/bin/env bash
# Only a self-authored sample and an in-memory account. No avatar is uploaded.
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
unset ULAC_CHECK_ONLY ULAC_WORKER_TEST
if [[ $# -gt 1 || ( $# == 1 && $1 != --failures && $1 != --no-sdk ) ]]; then
    echo "Usage: $0 [--failures|--no-sdk]" >&2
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
if [[ ${1:-} == --failures ]]; then
    install_distribution
    cp checks/AvatarUpload/FailedWorker.cs "$project/Packages/$pkg/Tools~/VerifyUpload.cs"
else
    ln -s "$PWD/packages/$pkg" "$project/Packages/$pkg"
fi
mkdir -p "$project/Assets/Editor/Upload"
cp checks/AvatarUpload/{UploadSmoke.cs,Test.asmref} "$project/Assets/Editor/Upload/"
cp checks/LocalAvatar/{AvatarDiffuse,AvatarLayers}.shader "$project/Assets/"
cp checks/LocalAvatar/{AudioSample,PlaybackSample,ControllerSample,DynamicsSample,ParticleSample,HumanoidSample,VerifyHumanoid}.cs "$project/Assets/Editor/"
import_local_avatar_sdk
test -s "$project/Library/ScriptAssemblies/Unilacrum.VRChat.Editor.dll"
run_local_avatar_editor -logFile "$project/create.log" -quit -executeMethod HumanoidSample.Create
if [[ ${1:-} == --failures ]]; then
    for fault in missing exit; do
        export ULAC_WORKER_TEST="$fault"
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
