#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
backend=${1:-assimp}
case "$backend" in
    assimp) bash native/build-assimp.sh ;;
    ufbx) bash native/ufbx/build.sh ;;
    *) echo "Usage: $0 [assimp|ufbx]" >&2; exit 2 ;;
esac
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-fbx.XXXXXXXX")
echo "FBX fixtures: $work"
p="$work/project"
mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{"com.unity.modules.physics":"1.0.0","com.unity.modules.animation":"1.0.0"}}' > "$p/Packages/manifest.json"
python3 checks/FbxFixtures/create.py "$p/Assets"
python3 checks/FbxFixtures/binary.py "$p/Assets/Binary.fbx"
collider_fixture() {
    cp "$p/Assets/$1.fbx" "$p/Assets/Collider$1.fbx"
    cat > "$p/Assets/Collider$1.fbx.meta" <<META
fileFormatVersion: 2
guid: 87644910f3a74ebe82fbd05cdc907b0$2
ModelImporter:
  serializedVersion: 22200
  meshes:
    addColliders: 1
    fileIdsGeneration: 2
    sortHierarchyByName: 1
META
}
collider_fixture Sample 1
cp checks/FbxFixtures/{FbxProbe,TriangleFixture}.cs "$p/Assets/Editor/"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -logFile "$work/editor.log" -executeMethod FbxProbe.Dump
dotnet build src/Unilacrum.Cli -c Release
cli=src/Unilacrum.Cli/bin/Release/net10.0/unilacrum-cli.dll
python3 checks/FbxFixtures/check.py "$p" "$cli"
# Import both with Unity metadata and directly from a fresh FBX.
python3 checks/FbxFixtures/colored.py "$p/Assets/Sample.fbx" "$p/Assets/Colored.fbx"
python3 checks/FbxFixtures/multi.py "$p/Assets/Colored.fbx" "$p/Assets/Multi.fbx"
python3 checks/FbxFixtures/material_modes.py "$p/Assets"
import_model() {
    LD_LIBRARY_PATH="$PWD/native/ufbx/bin${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" \
        dotnet "$cli" model-to-scene "$1" "$2" --backend "$backend"
}
collider_fixture Multi 2
python3 checks/FbxFixtures/swap_uvs.py "$p/Assets"
python3 checks/FbxFixtures/disabled_components.py "$p/Assets"
# Assimp cannot project enabled cameras or lights.
if [[ $backend == assimp ]]; then
    for kind in Camera Light; do
        model="$work/$kind.fbx"
        cp "$p/Assets/Disabled.fbx" "$model"
        sed "s/import${kind}s: 0/import${kind}s: 1/" "$p/Assets/Disabled.fbx.meta" > "$model.meta"
        if import_model "$model" "$work/$kind.ulac" > "$work/$kind.log" 2>&1; then
            echo "Unexpected success with $kind enabled" >&2
            exit 1
        fi
        grep -F "FBX ${kind,,} import is unsupported." "$work/$kind.log"
    done
fi
python3 checks/FbxFixtures/axes.py "$p/Assets"
bases=()
for file in "$p"/Assets/Basis_*.fbx "$p"/Assets/Baked_*.fbx; do bases+=("$(basename "$file" .fbx)"); done
for name in MatMode0None ColliderSample ColliderMulti Sample Binary Colored Multi SwapSample SwapColored SwapMulti Disabled "${bases[@]}"; do
    mkdir "$p/Assets/Embedded$name"
    import_model "$p/Assets/$name.fbx" "$work/$name.ulac"
    dotnet "$cli" scene-to-yaml "$work/$name.ulac" "$p/Assets/Embedded$name/$name.prefab"
done
if [[ $backend == ufbx ]]; then
    python3 checks/FbxFixtures/multi.py "$p/Assets/Colored.fbx" "$p/Assets/ExtraUV.fbx" 10
    import_model "$p/Assets/ExtraUV.fbx" "$p/ExtraUV.ulac"
    python3 checks/FbxFixtures/primitives.py "$p/Assets"
    for name in Primitive{0..16}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    python3 checks/FbxFixtures/keep_quads.py "$p/Assets"
    for name in KeepQuad{0..9}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    python3 checks/FbxFixtures/lods.py "$p/Assets"
    for model in "$p"/Assets/Level*.fbx; do
        name=$(basename "$model" .fbx)
        import_model "$model" "$p/$name.ulac"
        dotnet "$cli" model-to-scene "$model" "$p/$name.assimp.ulac" --backend assimp
    done
    python3 checks/FbxFixtures/color_layers.py "$p/Assets"
    mkdir "$p/Assets/EmbeddedLayers"
    import_model "$p/Assets/Layers.fbx" "$work/Layers.ulac"
    dotnet "$cli" scene-to-yaml "$work/Layers.ulac" "$p/Assets/EmbeddedLayers/Layers.prefab"
    python3 checks/FbxFixtures/textured.py "$p/Assets"
    python3 checks/FbxFixtures/layered.py "$p/Assets"
    for model in "$p"/Assets/Direct*.fbx "$p"/Assets/MixedMap*.fbx "$p"/Assets/TexSlot*.fbx; do
        import_model "$model" "$p/$(basename "$model" .fbx).ulac"
    done
    for model in Layered10 Layered11 Layered20 Layered21 LayeredEmissiveColor LayeredNormalMap LayeredBump; do
        import_model "$p/Assets/$model.fbx" "$p/$model.ulac"
    done
    for model in Textured GlowMap GlowDual GlowDark GlowLegacy TileDiffuse TileMirror TileZero GlowTile BumpNormal BumpZero BumpBoth BumpLegacy; do
        import_model "$p/Assets/$model.fbx" "$p/$model.ulac"
    done
    python3 checks/FbxFixtures/weld.py "$p/Assets"
    python3 checks/FbxFixtures/edge_materials.py "$p/Assets"
    for model in "$p"/Assets/MatMode[12]*.fbx; do
        import_model "$model" "$p/$(basename "$model" .fbx).ulac"
    done
    python3 checks/FbxFixtures/quads.py "$p/Assets"
    python3 checks/FbxFixtures/ngons.py "$p/Assets"
    for polygon in "$p"/Assets/CalcNormal*.fbx "$p"/Assets/Quad*.fbx "$p"/Assets/Ngon*.fbx; do
        import_model "$polygon" "$p/$(basename "$polygon" .fbx).ulac"
    done
    for name in UnmergedWeld UnmergedNearUV UnmergedSeam UnmergedMirror Weld Seam ColorMerge ColorSplit AlphaSplit NearUV FarUV NearNormal FarNormal NormalInside NormalOutside TangentInside TangentOutside Skew Mirror SplitEdge SmoothEdge Opposite Degenerate Collapsed; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    cp "$p/Assets/Colored.fbx" "$work/Remapped.fbx"
    cat > "$work/Remapped.fbx.meta" <<'META'
fileFormatVersion: 2
guid: 22222222222222222222222222222222
ModelImporter:
  externalObjects:
  - first:
      type: UnityEngine:Material
      assembly: UnityEngine.CoreModule
      name: Coral
    second: {fileID: 2100000, guid: 11111111111111111111111111111111, type: 2}
META
    import_model "$work/Remapped.fbx" "$p/Remapped.ulac"
    python3 checks/FbxFixtures/deformed.py "$p/Assets/Sample.fbx" "$p/Assets/Deformed.fbx"
    collider_fixture Deformed 3
    import_model "$p/Assets/ColliderDeformed.fbx" "$work/ColliderDeformed.ulac"
    import_model "$p/Assets/Deformed.fbx" "$p/Deformed.ulac"
    python3 checks/FbxFixtures/skin_modes.py "$p/Assets"
    python3 checks/FbxFixtures/bone_palette.py "$p/Assets"
    for name in Collapse{0..7} ZeroScale{0..7} NoCluster{0..7} Unused{0..5}{0,1} Signed{0..5} ExtraBone{0..5}{0,1} AuxBone{0..7} Palette{0..4} OrderBone{0..4} Branch{0..7} Tree{0..7}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    for name in SkinRigid SkinDualQuaternion SkinBlend SkinSplit SkinSplitReverse SkinOverlap SkinOverlapReverse; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    python3 checks/FbxFixtures/deformed.py "$p/Assets/Sample.fbx" "$p/Assets/Weights.fbx" Weights
    import_model "$p/Assets/Weights.fbx" "$p/Weights.ulac"
    for options in "2 0.001" "6 0.001" "6 0.1" "6 0.45" "6 0"; do
        read -r limit minimum <<< "$options"
        name="Weights${limit}_${minimum}"
        cp "$p/Assets/Weights.fbx" "$p/Assets/$name.fbx"
        cat > "$p/Assets/$name.fbx.meta" <<META
fileFormatVersion: 2
guid: $(printf '600000000000000000000000%08d' "$limit${minimum//./}")
ModelImporter:
  serializedVersion: 22200
  meshes:
    skinWeightsMode: 1
    maxBonesPerVertex: $limit
    minBoneWeight: $minimum
META
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    python3 checks/FbxFixtures/cameras.py "$p/Assets"
    for name in Cam SimpleCam CamLimit{,Simple}{Reverse,Close,Negative,Small,Tiny,Wide,Zero,NegLens}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    python3 checks/FbxFixtures/lights.py "$p/Assets"
    import_model "$p/Assets/Lamp.fbx" "$p/Lamp.ulac"
    import_model "$p/Assets/LampLimits.fbx" "$p/LampLimits.ulac"
    python3 checks/FbxFixtures/visibility.py "$p/Assets"
    for model in "$p"/Assets/Visibility*.fbx; do
        import_model "$model" "$p/$(basename "$model" .fbx).ulac"
    done
    for tangent in 2 3; do
        for mode in 0 1; do
            for corner in 0 1 2 3; do
                name="FlexQuad$tangent$mode$corner"
                python3 checks/FbxFixtures/deformed.py "$p/Assets/QuadSquare.fbx" "$p/Assets/$name.fbx" "Quad$corner"
                cat > "$p/Assets/$name.fbx.meta" <<META
fileFormatVersion: 2
guid: 33221155555555555555555555555$tangent$mode$corner
ModelImporter:
  serializedVersion: 22200
  tangentSpace:
    blendShapeNormalImportMode: $mode
    tangentImportMode: $tangent
META
                import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
            done
        done
    done
    # The same bent surface with imported normals, with and without FBX smoothing.
    for spec in Fixed:4:1:1 Smooth:Groups:1:2 Weighted:4:0:3; do
        IFS=: read -r label source legacy id <<< "$spec"
        name="FlexNormals$label"
        python3 checks/FbxFixtures/deformed.py "$p/Assets/CalcNormal$source.fbx" "$p/Assets/$name.fbx" Missing
        cat > "$p/Assets/$name.fbx.meta" <<META
fileFormatVersion: 2
guid: e40a9ff0b736415389d49c1e846a421$id
ModelImporter:
  serializedVersion: 22200
  tangentSpace:
    normalImportMode: 0
    tangentImportMode: 3
    normalCalculationMode: 4
    normalSmoothAngle: 80
    legacyComputeAllNormalsFromSmoothingGroupsWhenMeshHasBlendShapes: $legacy
    blendShapeNormalImportMode: 1
META
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    for shape in Joined Filtered DifferentSkin DifferentShape ShapeInside ShapeOutside Converge Diverge LaterSplit EarlySplit NormalSplit Inbetween EqualWeights ReverseWeights Slide Out Split Authored Zero Missing NoTangents Tiny Above; do
        python3 checks/FbxFixtures/deformed.py "$p/Assets/Weld.fbx" "$p/Assets/Flex$shape.fbx" "$shape"
        case "$shape" in
            Authored) suffix=5;;
            Zero) suffix=6;;
            Missing) suffix=7;;
            NoTangents) suffix=8;;
            Tiny) suffix=9;;
            Above) suffix=a;;
            NormalSplit) suffix=b;;
            *) suffix=;;
        esac
        if [[ -n $suffix ]]; then
            cat > "$p/Assets/Flex$shape.fbx.meta" <<META
fileFormatVersion: 2
guid: 5555555555555555555555555555555$suffix
ModelImporter:
  serializedVersion: 22200
  tangentSpace:
    blendShapeNormalImportMode: 0
META
            if [[ $shape == NoTangents || $shape == NormalSplit ]]; then
                echo '    tangentImportMode: 2' >> "$p/Assets/Flex$shape.fbx.meta"
            fi
        fi
        import_model "$p/Assets/Flex$shape.fbx" "$p/Flex$shape.ulac"
    done
    python3 checks/FbxFixtures/mesh_settings.py "$p/Assets"
    for name in MeshFlags{0..9}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    for name in MeshFlags{0,1,2,6,7}; do
        backend=assimp import_model "$p/Assets/$name.fbx" "$p/$name.assimp.ulac"
    done
    python3 checks/FbxFixtures/shape_names.py "$p/Assets/FlexLaterSplit.fbx" "$p/Assets"
    python3 checks/FbxFixtures/opening_edges.py "$p/Assets/FlexLaterSplit.fbx" "$p/Assets"
    for name in ShapeFallback ShapeWeights ShapeNamedWeights ShapeWeights{Old,New,Off,On} SharedName Edge{Static,Skin,Tiny,Shape}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    cp "$p/Assets/FlexJoined.fbx" "$p/Assets/Separate.fbx"
    cat > "$p/Assets/Separate.fbx.meta" <<META
fileFormatVersion: 2
guid: 95ba73edc61a46e68c51bed1101a2a04
ModelImporter:
  serializedVersion: 22200
  meshes:
    weldVertices: 0
META
    import_model "$p/Assets/Separate.fbx" "$p/Separate.ulac"
    for mode in NoNormals NoShapes; do
        cp "$p/Assets/FlexSplit.fbx" "$p/Assets/Flex$mode.fbx"
        if [[ $mode == NoNormals ]]; then
            guid=33333333333333333333333333333333
            setting=$'tangentSpace:\n    blendShapeNormalImportMode: 2'
        else
            guid=44444444444444444444444444444444
            setting=$'meshes:\n    importBlendShapes: 0'
        fi
        printf 'fileFormatVersion: 2\nguid: %s\nModelImporter:\n  serializedVersion: 22200\n  %s\n' \
            "$guid" "$setting" > "$p/Assets/Flex$mode.fbx.meta"
        import_model "$p/Assets/Flex$mode.fbx" "$p/Flex$mode.ulac"
    done
    python3 checks/FbxFixtures/humanoid.py "$p/Assets"
    python3 checks/FbxFixtures/constraints.py "$p/Assets"
    python3 checks/FbxFixtures/animated.py "$p/Assets"
    for name in Optimized{0..4}{0..4} MixedRig{0..2}{0..4} LegacyHit{0..25} LegacyPair{0..19} LegacySkin{0..15} LegacyBounds{0..6} LegacyRig{0..6}{0..4} CheckAnimated CheckSample CheckLightOnly; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    python3 checks/FbxFixtures/look_at.py "$p/Assets"
    for name in OldClip{0,1,2,4,8} OldSplit{1,2} Bound{0..7} BoundMove{0..3} Aimed{0..8} Follow{0..21} MotionFollow{0..8} CustomMotion{0..12} MaterialMotion{0..8} OneMat{0..23} MultiMotion{0..15}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    python3 checks/FbxFixtures/node_names.py "$p/Assets"
    for model in "$p"/Assets/NodeNames[0-7][0-3].fbx; do
        name=$(basename "$model" .fbx)
        import_model "$model" "$p/$name.ulac"
        dotnet "$cli" model-to-scene "$model" "$p/$name.assimp.ulac" --backend assimp
    done
    import_model "$p/Assets/NamedMotion.fbx" "$p/NamedMotion.ulac"
    python3 checks/FbxFixtures/attributes.py "$p/Assets"
    for name in Multi MeshPair{0,1}{0..3}; do
        dotnet "$cli" model-to-scene "$p/Assets/$name.fbx" "$p/$name.assimp.ulac" --backend assimp
    done
    for name in AttrPairs Attr{Motion,Idle,Reverse}{Cam,Lamp} {Mesh,Skin}Pair{0,1}{0..3}; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    for model in Wave Stride Reach OffsetGoals Grip Human AutoHuman TallHuman PrefixHuman SideHuman NestedHuman ScaledHuman AposeHuman OffsetHuman BentHuman MildHuman FingerHuman JointHuman PartialHuman CurlHuman SingleSpine ShortChest UpperTorso NumberedTorso LowShoulders Torso{4..11} SourceSnapshot; do
        import_model "$p/Assets/$model.fbx" "$p/$model.ulac"
    done
    for model in Sample Deformed Animated VisibilityOnlyShape VisibilityOnlySkin; do
        for mode in 0 1 2 3; do
            name="Generic$model$mode"
            cp "$p/Assets/$model.fbx" "$p/Assets/$name.fbx"
            cat > "$p/Assets/$name.fbx.meta" <<META
fileFormatVersion: 2
guid: $(printf '%s' "$name" | md5sum | cut -c1-32)
ModelImporter:
  serializedVersion: 22200
  animationType: 2
  avatarSetup: $((mode == 3 ? 2 : mode > 0))
  importAnimation: $((mode != 2))
META
            if [[ $mode == 3 ]]; then
                source_guid=$(printf 'Generic%s1' "$model" | md5sum | cut -c1-32)
                printf '  lastHumanDescriptionAvatarSource: {fileID: 9000000, guid: %s, type: 3}\n' "$source_guid" >> "$p/Assets/$name.fbx.meta"
            fi
            if [[ $name == GenericDeformed2 ]]; then
                printf '  humanDescription:\n    rootMotionBoneName: Arm\n' >> "$p/Assets/$name.fbx.meta"
            fi
            import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
        done
    done
    for name in ZMotion Cam Lamp Deformed; do
        cp "$p/Assets/$name.fbx" "$p/Assets/Bake$name.fbx"
        printf "fileFormatVersion: 2\nguid: %s\nModelImporter:\n  serializedVersion: 22200\n  meshes:\n    bakeAxisConversion: 1\n" "$(printf "Bake%s" "$name" | md5sum | cut -c1-32)" > "$p/Assets/Bake$name.fbx.meta"
        import_model "$p/Assets/Bake$name.fbx" "$p/Bake$name.ulac"
    done
    import_model "$p/Assets/HumanMirror.fbx" "$p/HumanMirror.ulac"
    import_model "$p/Assets/Animated.fbx" "$p/Animated.ulac"
    import_model "$p/Assets/NoKeys.fbx" "$p/NoKeys.ulac"
    import_model "$p/Assets/Signals.fbx" "$p/Signals.ulac"
    import_model "$p/Assets/Parametric.fbx" "$p/Parametric.ulac"
    import_model "$p/Assets/Masked.fbx" "$p/Masked.ulac"
    import_model "$p/Assets/CopiedMask.fbx" "$p/CopiedMask.ulac"
    import_model "$p/Assets/MaskOnly.fbx" "$p/MaskOnly.ulac"
    for name in SharedBoth SharedReverse SharedFirst SharedSecond AddPose AddShift AddMixed AddLamp LoopArm LoopTurn LoopTilt LoopHeight LoopFree LoopLamp LoopPath LoopVisible Travel Heading Lift ChildTravel PathTravel SoloTravel StillTravel StartTravel DefaultTravel MixedTravel ZMotion Projection ProjectionRaw ProjectionFine MotionLamp MotionColors MotionCam MotionSensor EmptyTake Constant Split BlinkThree BlinkRise BlinkFraction BlinkDark BlinkSkin BlinkParent BlinkIndependent BlinkIgnored; do
        import_model "$p/Assets/$name.fbx" "$p/$name.ulac"
    done
    dotnet build unity -c Release -p:UnityManaged="$data/Managed/UnityEngine"
    out=unity/bin/Release/netstandard2.1
    cp "$out"/{Unilacrum.Exchange,Unilacrum.Unity.Runtime,Google.Protobuf,System.Runtime.CompilerServices.Unsafe}.dll "$p/Assets/"
    mkdir -p "$p/Assets/Editor/Importer"
    cp editor/{HumanMotionImporter,AnimationClipExporter}.cs packaging/Unilacrum.Editor.asmdef "$p/Assets/Editor/Importer/"
    cp checks/FbxFixtures/{DeformedProbe,AnimatedProbe,TextureProbe}.cs "$p/Assets/Editor/"
    verify=DeformedProbe.VerifyAll
else
    verify=FbxProbe.Verify
fi
dotnet "$cli" flatten-prefab "$p" Assets/Container.prefab "$p/Assets/Flat.prefab"
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -logFile "$work/verify.log" -executeMethod "$verify"
if [[ $backend == ufbx ]]; then
    grep -F DEFORMED_WELD_OK "$work/verify.log"
    grep -F DEFORMATION_OK "$work/verify.log"
    grep -F HUMAN_SOURCE_OK "$work/verify.log"
    grep -F "HUMAN_MOTION_OK Wave" "$work/verify.log"
    grep -F "HUMAN_MOTION_OK Stride" "$work/verify.log"
    grep -F "HUMAN_MOTION_OK Reach" "$work/verify.log"
    grep -F "HUMAN_MOTION_OK OffsetGoals" "$work/verify.log"
    grep -F "HUMAN_MOTION_OK Grip" "$work/verify.log"
    grep -F HUMAN_PLAYBACK_OK "$work/verify.log"
    grep -F "REDUCED_GRIP_OK" "$work/verify.log"
    grep -F HUMANOID_OK "$work/verify.log"
    grep -F AVATARS_OK "$work/verify.log"
    grep -F MIXED_RIG_OK "$work/verify.log"
    grep -F OPTIMIZED_RIG_OK "$work/verify.log"
    grep -F COLLIDERS_OK "$work/verify.log"
    grep -F VISIBILITY_OK "$work/verify.log"
    grep -F LIGHTS_OK "$work/verify.log"
    grep -F CAMERAS_OK "$work/verify.log"
    grep -F SHARED_SHAPES_OK "$work/verify.log"
    grep -F ANIMATION_OK "$work/verify.log"
    grep -F MATERIAL_MOTION_OK "$work/verify.log"
    grep -F CUSTOM_PROPERTIES_OK "$work/verify.log"
    grep -F CONSTRAINT_MOTION_OK "$work/verify.log"
    grep -F TRANSFORM_CONSTRAINTS_OK "$work/verify.log"
    grep -F LOOK_AT_OK "$work/verify.log"
    grep -F CLIP_SETTINGS_OK "$work/verify.log"
    grep -F CLIP_EXPORT_OK "$work/verify.log"
    grep -F IMPORTED_CURVES_OK "$work/verify.log"
    grep -F PRIMITIVES_OK "$work/verify.log"
    grep -F MESH_SETTINGS_OK "$work/verify.log"
    grep -Fx COLLIDER_MESHES_OK "$work/verify.log"
    grep -F SKIN_BOUNDS_OK "$work/verify.log"
    grep -F BONE_PALETTE_OK "$work/verify.log"
    grep -F CLIP_PLAYBACK_OK "$work/verify.log"
    grep -F LEGACY_PLAYERS_OK "$work/verify.log"
    grep -F KEEP_QUADS_OK "$work/verify.log"
    grep -F LOD_GROUPS_OK "$work/verify.log"
    grep -F FBX_NAMES_OK "$work/verify.log"
    grep -F CLIP_SELECTION_OK "$work/verify.log"
    grep -F EVENTS_OK "$work/verify.log"
    grep -F MOTION_OK "$work/verify.log"
    grep -F LOOP_OK "$work/verify.log"
    grep -Fx ADDITIVE_OK "$work/verify.log"
    grep -Fx HUMAN_ADDITIVE_OK "$work/verify.log"
    grep -Fx CURVES_OK "$work/verify.log"
    grep -F MASKS_OK "$work/verify.log"
    grep -F REMAP_OK "$work/verify.log"
    grep -F TEXTURE_OK "$work/verify.log"
    grep -F WELD_OK "$work/verify.log"
fi
grep -E 'FBX_COMPARE|FBX_NUMERIC|probe verified' "$work/verify.log"
