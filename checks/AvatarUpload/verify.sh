#!/usr/bin/env bash
# Only a self-authored sample and an in-memory account. No avatar is uploaded.
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
unset ULAC_CHECK_ONLY
export ULAC_SHADER_PROFILE=sample
source checks/LocalAvatar/project.sh
create_local_avatar_project sdk
pkg=io.github.reinas-64892.unilacrum.unity
ln -s "$PWD/packages/$pkg" "$project/Packages/$pkg"
mkdir -p "$project/Assets/Editor/Upload"
cp checks/AvatarUpload/{UploadSmoke.cs,Test.asmref} "$project/Assets/Editor/Upload/"
cp checks/LocalAvatar/{AvatarDiffuse,AvatarLayers}.shader "$project/Assets/"
cp checks/LocalAvatar/{AudioSample,PlaybackSample,ControllerSample,DynamicsSample,ParticleSample,HumanoidSample,VerifyHumanoid}.cs "$project/Assets/Editor/"
import_local_avatar_sdk
test -s "$project/Library/ScriptAssemblies/Unilacrum.VRChat.Editor.dll"
run_local_avatar_editor -logFile "$project/create.log" -quit -executeMethod HumanoidSample.Create
run_local_avatar_editor -logFile "$project/upload.log" -executeMethod UploadSmoke.Run
grep '^ULAC_UPLOAD_WORKFLOW_OK' "$project/upload.log"
export ULAC_CHECK_ONLY=1
run_local_avatar_editor -logFile "$project/offline.log" -executeMethod UploadSmoke.Run
grep '^ULAC_UPLOAD_OFFLINE_OK' "$project/offline.log"
