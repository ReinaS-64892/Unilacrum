#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
target=${1:-Linux64}
case "$target" in
    Linux64) expected=StandaloneLinux64 ;;
    Win64) expected=StandaloneWindows64 ;;
    *) echo "Usage: $0 [Linux64|Win64] [ufbx]" >&2; exit 2 ;;
esac
case "${2:-}" in
    "") bash native/build-assimp.sh ;;
    ufbx) bash native/ufbx/build.sh ;;
    *) echo "Usage: $0 [Linux64|Win64] [ufbx]" >&2; exit 2 ;;
esac
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-bundle.XXXXXXXX")
echo "Bundle project and log: $work"
p="$work/project"
mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
cp editor/BundleBuilder.cs checks/FbxFixtures/TriangleFixture.cs checks/{RoomFixture,SkinFixture,BundleSmoke,BundleCapture}.cs checks/BundleCompatibility/{Snapshot,Comparison}.cs "$p/Assets/Editor/"
printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.physics":"1.0.0","com.unity.modules.animation":"1.0.0"}}' > "$p/Packages/manifest.json"
dotnet run -c Release --project samples -- "$work/sample.ulac"
if [[ ${2:-} == ufbx ]]; then
    mkdir "$work/fbx"
    python3 checks/FbxFixtures/create.py "$work/fbx"
    python3 checks/FbxFixtures/colored.py "$work/fbx/Sample.fbx" "$work/fbx/Colored.fbx"
    python3 checks/FbxFixtures/multi.py "$work/fbx/Colored.fbx" "$work/fbx/Multi.fbx"
    python3 checks/FbxFixtures/material_modes.py "$work/fbx"
    cp "$work/fbx/"MatMode2{Hdr,Opacity,Zero,Glow,GlowGlass,GlowOff,Phong,PhongHigh,PhongGlass}.fbx{,.meta} "$p/Assets/"
    python3 checks/FbxFixtures/textured.py "$work/fbx"
    cp "$work/fbx/"TexSlot{1,2}TransparentColor.fbx{,.meta} "$p/Assets/"
    cp "$work/fbx/"{Textured.fbx,Grid.png,Bump*.fbx,Bump*.fbx.meta,Tile*.fbx,Tile*.fbx.meta,Glow*.fbx,Glow*.fbx.meta} "$p/Assets/"
    cp checks/FbxFixtures/Stand.fbx{,.meta} "$p/Assets/"
    export LD_LIBRARY_PATH="$PWD/native/ufbx/bin${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
    dotnet build -c Release src/Unilacrum.Cli
    cli=src/Unilacrum.Cli/bin/Release/net10.0/unilacrum-cli.dll
    dotnet "$cli" model-to-scene "$p/Assets/Stand.fbx" "$work/input.ulac" --backend ufbx
    cp "$work/fbx/"{Colored,Multi}.fbx "$p/Assets/"
    cp "$work/fbx/Multi.fbx" "$p/Assets/ColliderMulti.fbx"
    cat > "$p/Assets/ColliderMulti.fbx.meta" <<'META'
fileFormatVersion: 2
guid: 87644910f3a74ebe82fbd05cdc907b02
ModelImporter:
  serializedVersion: 22200
  meshes:
    addColliders: 1
    fileIdsGeneration: 2
    sortHierarchyByName: 1
META
    python3 checks/FbxFixtures/deformed.py "$work/fbx/Sample.fbx" "$p/Assets/Deformed.fbx"
    python3 checks/FbxFixtures/deformed.py "$work/fbx/Sample.fbx" "$p/Assets/Weights.fbx" Weights
    cat > "$p/Assets/Weights.fbx.meta" <<'META'
fileFormatVersion: 2
guid: 60000000000000000000000000100000
ModelImporter:
  serializedVersion: 22200
  meshes:
    skinWeightsMode: 1
    maxBonesPerVertex: 6
    minBoneWeight: 0
META
    cp "$p/Assets/Deformed.fbx" "$work/fbx/"
    python3 checks/FbxFixtures/bone_palette.py "$work/fbx"
    cp "$work/fbx/"{NoCluster0,NoCluster2,AuxBone2,ExtraBone10}.fbx{,.meta} "$p/Assets/"
    python3 checks/FbxFixtures/visibility.py "$work/fbx"
    cp "$work/fbx/"VisibilityOnly{Skin,Shape}.fbx "$p/Assets/"
    python3 checks/FbxFixtures/weld.py "$work/fbx"
    shapes=(Joined DifferentSkin DifferentShape Converge Diverge LaterSplit EarlySplit NormalSplit Inbetween)
    skinned=(Deformed Weights NoCluster0 NoCluster2 AuxBone2 ExtraBone10 VisibilityOnlySkin VisibilityOnlyShape ShapeFallback ShapeWeights SharedName "${shapes[@]}")
    for kind in "${shapes[@]}"; do
        python3 checks/FbxFixtures/deformed.py "$work/fbx/Weld.fbx" "$p/Assets/$kind.fbx" "$kind"
    done
    python3 checks/FbxFixtures/shape_names.py "$p/Assets/LaterSplit.fbx" "$p/Assets"
    cat > "$p/Assets/NormalSplit.fbx.meta" <<'META'
fileFormatVersion: 2
guid: 5555555555555555555555555555555b
ModelImporter:
  serializedVersion: 22200
  tangentSpace:
    blendShapeNormalImportMode: 0
    tangentImportMode: 2
META
    python3 checks/FbxFixtures/cameras.py "$work/fbx"
    python3 checks/FbxFixtures/lights.py "$work/fbx"
    cp "$work/fbx/"{Cam.fbx,SimpleCam.fbx,SimpleCam.fbx.meta,Lamp.fbx,LampLimits.fbx} "$p/Assets/"
    for model in TexSlot1TransparentColor TexSlot2TransparentColor Cam SimpleCam Lamp LampLimits Textured GlowMap GlowDual GlowDark GlowLegacy TileDiffuse TileMirror TileZero GlowTile BumpNormal BumpZero BumpBoth BumpLegacy Colored Multi MatMode2Hdr MatMode2Opacity MatMode2Zero MatMode2Glow MatMode2GlowGlass MatMode2GlowOff MatMode2Phong MatMode2PhongHigh MatMode2PhongGlass ColliderMulti "${skinned[@]}"; do
        dotnet "$cli" model-to-scene "$p/Assets/$model.fbx" "$work/$model.input.ulac" --backend ufbx
    done
fi
dotnet run -c Release --project checks/BundleCompatibility -- "$work" "$expected"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -buildTarget "$target" -logFile "$work/editor.log" -executeMethod BundleSmoke.Run
grep -F "UNILACRUM_BUNDLE_OK $version" "$work/editor.log"
grep -F "\"target\": \"$expected\"" "$work/compatibility.json"
echo "Report: $work/compatibility.json"
if [[ ${2:-} == ufbx ]]; then
    grep -F '"expected": "unity-fbx"' "$work/compatibility.json" >/dev/null
    grep -F "TEXTURE_BUNDLE_OK" "$work/editor.log"
    for model in "${skinned[@]}"; do
        grep -F "SKIN_BUNDLE_OK $model" "$work/editor.log"
    done
    grep -F "FBX_NUMERIC bundle-" "$work/editor.log"
fi
