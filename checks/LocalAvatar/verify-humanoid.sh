#!/usr/bin/env bash
set -euo pipefail
if [[ $# != 0 ]]; then
    echo "Usage: $0" >&2
    exit 2
fi
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project sdk
add_local_avatar_runtime
cp checks/LocalAvatar/AvatarDiffuse.shader "$project/Assets/"
cp editor/SerializedObjectCapture.cs checks/LocalAvatar/{CaptureAvatar,LocalShaderCapture,HumanoidSample,VerifyHumanoid}.cs \
    "$project/Assets/Editor/"
bash checks/LocalAvatar/prepare-avatar-shader.sh "$project/AvatarShader.ulac"

run_local_avatar_editor -logFile "$project/import.log" -quit
run_local_avatar_editor -logFile "$project/create.log" -quit -executeMethod HumanoidSample.Create
test -s "$project/Assets/Humanoid.unity"
ULAC_SCENE=Assets/Humanoid.unity run_local_avatar_editor -logFile "$project/capture.log" -executeMethod CaptureAvatar.Run
test -s "$project/built.ulac"
grep -F 'ULAC_CAPTURE_OK' "$project/capture.log"

# Only verify the self-authored sample produced by this invocation.
bash checks/LocalAvatar/write-avatar.sh "$project/built.ulac" "$project"
test -s "$project/UnilacrumAvatarDirect.vrca"
run_local_avatar_editor -logFile "$project/verify.log" -quit -executeMethod VerifyHumanoid.Run
grep -F 'HUMANOID_DIRECT_OK' "$project/verify.log"
