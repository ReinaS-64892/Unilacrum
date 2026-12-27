#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Editor-side fixture authoring and public API verification only. The .NET
# importer and Local Test writer run between two separate Editor sessions.
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
source checks/LocalAvatar/project.sh
create_local_avatar_project sdk
add_local_avatar_runtime
import_local_avatar_sdk
cp checks/LocalAvatar/ControllerSample.cs checks/AvatarPlayback/PlaybackFixture.cs "$project/Assets/Editor/"
dotnet run -c Release --project checks/HumanoidRig -- "$project"
run_local_avatar_editor -logFile "$project/source.log" -quit -executeMethod PlaybackFixture.Create
grep -qF PLAYBACK_SOURCE_OK "$project/source.log"
dotnet run -c Release --project checks/AvatarPlayback -- "$project"
bash checks/LocalAvatar/compile-diffuse.sh "$project/Shader.ulac"
dotnet run -c Release --project checks/LocalAvatar/Writer -- --humanoid \
    "$project/Shader.ulac" "$project/Playback.ulac" checks/LocalAvatar/local-test.json "$project/Playback.vrca"
run_local_avatar_editor -logFile "$project/verify.log" -quit -executeMethod PlaybackFixture.Verify
grep -E 'PLAYBACK_.*_OK|HUMANOID_.*_OK' "$project/verify.log"
grep -qF PLAYBACK_BUNDLE_OK "$project/verify.log"
