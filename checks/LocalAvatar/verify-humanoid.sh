#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
unset ULAC_SHADER_PROFILE ULAC_SCENE ULAC_PREFAB
if [[ $# == 1 && $1 == --shaders ]]; then
    export ULAC_SHADER_PROFILE=sample
elif [[ $# != 0 ]]; then
    echo "Usage: $0 [--shaders]" >&2
    exit 2
fi
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project sdk
add_local_avatar_runtime
cp src/Unilacrum.AssetBundle/AnimationSampling.cs "$project/Assets/Editor/"
cp checks/LocalAvatar/AvatarDiffuse.shader "$project/Assets/"
cp packages/io.github.reinas-64892.unilacrum.unity/Editor/VRChat/AvatarParticles.shader "$project/Assets/"
cp editor/SerializedObjectCapture.cs checks/LocalAvatar/{CaptureAvatar,AvatarCapture,AvatarDynamicsCapture,AvatarAudioCapture,AvatarPlaybackCapture,AvatarControllerCapture,AvatarAnimationCapture,AudioSample,PlaybackSample,ControllerSample,DynamicsSample,ParticleSample,LocalShaderCapture,HumanoidSample,VerifyHumanoid,SerializedFieldSample}.cs \
    "$project/Assets/Editor/"
if [[ ${ULAC_SHADER_PROFILE:-} == sample ]]; then
    cp checks/LocalAvatar/AvatarLayers.shader "$project/Assets/"
else
    bash checks/LocalAvatar/prepare-avatar-shader.sh "$project/AvatarShader.ulac"
fi

import_local_avatar_sdk
run_local_avatar_editor -logFile "$project/create.log" -quit -executeMethod HumanoidSample.Create
test -s "$project/Assets/Humanoid.unity"
if [[ ${ULAC_SHADER_PROFILE:-} == sample ]]; then
    export ULAC_PREFAB=Assets/Humanoid.prefab
else
    export ULAC_SCENE=Assets/Humanoid.unity
fi
run_local_avatar_editor -logFile "$project/capture.log" -executeMethod CaptureAvatar.Run
test -s "$project/built.ulac"
grep -F 'ULAC_CAPTURE_OK' "$project/capture.log"
grep -F 'ULAC_SCRIPT_REFRESH' "$project/capture.log"
run_local_avatar_editor -logFile "$project/fields.log" -quit -executeMethod SerializedFieldSample.VerifyAvatar
grep -F 'ULAC_PRIVATE_FIELDS_OK' "$project/fields.log"
grep -F 'ULAC_SCRIPT_FIELDS_OK' "$project/fields.log"
grep -F 'ULAC_PLAYER_FIELDS_OK' "$project/fields.log"

# Only verify the self-authored sample produced by this invocation.
bash checks/LocalAvatar/write-avatar.sh "$project/built.ulac" "$project"
test -s "$project/UnilacrumAvatarDirect.vrca"
run_local_avatar_editor -logFile "$project/verify.log" -executeMethod VerifyHumanoid.Run
grep -F 'HUMANOID_SERIALIZED_SETTINGS_OK' "$project/verify.log"
if [[ ${ULAC_SHADER_PROFILE:-} == sample ]]; then
    grep -F 'HUMANOID_SHADERS_OK' "$project/verify.log"
fi
grep -F 'HUMANOID_PARTICLES_OK' "$project/verify.log"
grep -F 'HUMANOID_DYNAMICS_OK' "$project/verify.log"
grep -F 'HUMANOID_PHYSICS_OK' "$project/verify.log"
grep -F 'HUMANOID_ANCHORS_OK' "$project/verify.log"
grep -F 'HUMANOID_MONITOR_OK' "$project/verify.log"
grep -F 'HUMANOID_STATIONS_OK' "$project/verify.log"
grep -F 'HUMANOID_AUDIO_OK' "$project/verify.log"
grep -F 'HUMANOID_PLAYBACK_OK' "$project/verify.log"
grep -F 'HUMANOID_MATERIAL_SWAP_OK' "$project/verify.log"
grep -F 'HUMANOID_EXPRESSIONS_OK' "$project/verify.log"
grep -F 'HUMANOID_MOTION_OK' "$project/verify.log"
grep -F 'HUMANOID_DIRECT_OK' "$project/verify.log"
