// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Generic;
using System.Linq;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using static Unilacrum.AssetBundle.TypeTree;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class ComponentLayout
    {
        static Field Byte(string name, int flags = 0) => new("UInt8", name, 1, flags);
        static Field UShort(string name, int flags = 0) => new("UInt16", name, 2, flags);
        static Field V2(string name) => Coordinates(name, "Vector2f", "xy");
        static Field Color(string name) => Coordinates(name, "ColorRGBA", "rgba").WithFlags(0, descendants: 1);
        static Field LayerMask(string name) => new("BitField", name, 4, version: 2,
            members: new[] { new Field("unsigned int", "m_Bits", 4, 0x400001) }, source: "LayerMask");

        static Field Gradient(string name)
        {
            var fields = new List<Field>();
            for (int i = 0; i < 8; i++) fields.Add(Color("key" + i));
            foreach (string time in new[] { "ctime", "atime" })
                for (int i = 0; i < 8; i++) fields.Add(UShort(time + i));
            fields.Add(Byte("m_Mode"));
            fields.Add(new Field("SInt8", "m_ColorSpace", 1));
            fields.Add(Byte("m_NumColorKeys"));
            fields.Add(Byte("m_NumAlphaKeys", Align));
            return Group(name, "Gradient", 2, fields.ToArray()).WithFlags(0, descendants: 1);
        }

        static Field ColorRange(string name) => Group(name, "MinMaxGradient", 2,
            UShort("minMaxState", Align), Color("minColor"), Color("maxColor"),
            Gradient("maxGradient"), Gradient("minGradient"));

        // Unused gradients in a player have two opaque white keys at the
        // endpoints. The Editor can retain old keys even in single-color mode.
        internal static class InactiveGradient
        {
            internal static readonly SnapshotField Max = Create("maxGradient");
            internal static readonly SnapshotField Min = Create("minGradient");

            static SnapshotField Create(string name)
            {
                var layout = Gradient(name);
                return SnapshotField.Group(name, layout.Source, layout.Members.Select(field =>
                {
                    if (field.Type == "ColorRGBA")
                    {
                        float value = field.Name is "key0" or "key1" ? 1f : 0f;
                        return SnapshotField.Group(field.Name, field.Source, field.Members.Select(channel =>
                            SnapshotField.Scalar(channel.Name, channel.Source, value)));
                    }
                    object scalar = field.Name switch
                    {
                        "ctime1" or "atime1" => (ulong)ushort.MaxValue,
                        "m_NumColorKeys" or "m_NumAlphaKeys" => 2UL,
                        "m_ColorSpace" => -1L,
                        _ => 0UL
                    };
                    return SnapshotField.Scalar(field.Name, field.Source, scalar);
                }));
            }
        }

        static Field Range(string name) => Group(name, "MinMaxCurve", 2,
            UShort("minMaxState", Align), Float("scalar"), Float("minScalar"), Curve("maxCurve"), Curve("minCurve"));

        static Field Module(string name, ushort version, params Field[] members) =>
            Group(name, name, version, members.Prepend(Bool("enabled")).ToArray());

        static Field[] Particles()
        {
            Field Parameter(string name) => Group(name, "MultiModeParameter", Float("value"),
                Int("mode"), Float("spread"), Range("speed"));
            var burst = Group("data", "ParticleSystemEmissionBurst", 2, Float("time"), Range("countCurve"),
                Int("cycleCount"), Float("repeatInterval"), Float("probability"));
            var emitter = Group("data", "SubEmitterData", 3, Link("emitter", "ParticleSystem"),
                Int("type"), Int("properties"), Float("emitProbability"));
            var custom = new List<Field>();
            for (int i = 0; i < 2; i++)
            {
                custom.Add(Int("mode" + i));
                custom.Add(Int("vectorComponentCount" + i));
                custom.Add(ColorRange("color" + i).WithEditorLabel("colorLabel" + i));
                for (int j = 0; j < 4; j++)
                    custom.Add(Range($"vector{i}_{j}").WithEditorLabel($"vectorLabel{i}_{j}"));
            }

            return new[] {
                Float("lengthInSec"), Float("simulationSpeed"), Int("stopAction"), Int("cullingMode"),
                Int("ringBufferMode"), V2("ringBufferLoopRange"), Int("emitterVelocityMode"),
                Bool("looping", 0), Bool("prewarm", 0), Bool("playOnAwake", 0), Bool("useUnscaledTime", 0),
                Bool("autoRandomSeed"), Range("startDelay").WithFlags(Align), Int("moveWithTransform", Align),
                Link("moveWithCustomTransform", "Transform"), Int("scalingMode"), Int("randomSeed"),
                Module("InitialModule", 3, Range("startLifetime"), Range("startSpeed"), ColorRange("startColor"),
                    Range("startSize"), Range("startSizeY"), Range("startSizeZ"),
                    Range("startRotationX"), Range("startRotationY"), Range("startRotation"),
                    Float("randomizeRotationDirection"), Int("gravitySource"), Int("maxNumParticles"),
                    V3("customEmitterVelocity"), Bool("size3D", 0), Bool("rotation3D"), Range("gravityModifier")),
                Module("ShapeModule", 6, Int("type"), Float("angle"), Float("length"), V3("boxThickness"),
                    Float("radiusThickness"), Float("donutRadius"), V3("m_Position"), V3("m_Rotation"), V3("m_Scale"),
                    Int("placementMode"), Int("m_MeshMaterialIndex"), Float("m_MeshNormalOffset"),
                    Group("m_MeshSpawn", "MultiModeParameter", Int("mode"), Float("spread"), Range("speed")),
                    Link("m_Mesh", "Mesh"), Link("m_MeshRenderer", "MeshRenderer"),
                    Link("m_SkinnedMeshRenderer", "SkinnedMeshRenderer"), Link("m_Sprite", "Sprite"),
                    Link("m_SpriteRenderer", "SpriteRenderer"), Bool("m_UseMeshMaterialIndex", 0),
                    Bool("m_UseMeshColors", 0), Bool("alignToDirection"), Link("m_Texture", "Texture2D"),
                    Int("m_TextureClipChannel"), Float("m_TextureClipThreshold"), Int("m_TextureUVChannel"),
                    Bool("m_TextureColorAffectsParticles", 0), Bool("m_TextureAlphaAffectsParticles", 0),
                    Bool("m_TextureBilinearFiltering"), Float("randomDirectionAmount"), Float("sphericalDirectionAmount"),
                    Float("randomPositionAmount"), Parameter("radius"), Parameter("arc")),
                Module("EmissionModule", 4, Range("rateOverTime"), Range("rateOverDistance"),
                    Int("m_BurstCount", Align), List("m_Bursts", burst)),
                Module("SizeModule", 1, Range("curve"), Range("y"), Range("z"), Bool("separateAxes")),
                Module("RotationModule", 1, Range("x"), Range("y"), Range("curve"), Bool("separateAxes")),
                Module("ColorModule", 1, ColorRange("gradient")),
                Module("UVModule", 2, Int("mode"), Int("timeMode"), Float("fps"), Range("frameOverTime"),
                    Range("startFrame"), V2("speedRange"), Int("tilesX"), Int("tilesY"), Int("animationType"),
                    Int("rowIndex"), Float("cycles"), Int("uvChannelMask"), Int("rowMode"),
                    List("sprites", Group("data", "SpriteData", Link("sprite", "Object"))), Float("flipU"), Float("flipV")),
                Module("VelocityModule", 1, Range("x"), Range("y"), Range("z"), Range("orbitalX"), Range("orbitalY"),
                    Range("orbitalZ"), Range("orbitalOffsetX"), Range("orbitalOffsetY"), Range("orbitalOffsetZ"),
                    Range("radial"), Range("speedModifier"), Bool("inWorldSpace")),
                Module("InheritVelocityModule", 1, Int("m_Mode"), Range("m_Curve")),
                Module("LifetimeByEmitterSpeedModule", 1, Range("m_Curve"), V2("m_Range")),
                Module("ForceModule", 1, Range("x"), Range("y"), Range("z"), Bool("inWorldSpace", 0), Bool("randomizePerFrame")),
                Module("ExternalForcesModule", 2, Range("multiplierCurve"), Int("influenceFilter"),
                    LayerMask("influenceMask"), List("influenceList", Link("data", "ParticleSystemForceField"))),
                Module("ClampVelocityModule", 1, Range("x"), Range("y"), Range("z"), Range("magnitude"),
                    Bool("separateAxis", 0), Bool("inWorldSpace", 0), Bool("multiplyDragByParticleSize", 0),
                    Bool("multiplyDragByParticleVelocity"), Float("dampen"), Range("drag")),
                Module("NoiseModule", 1, Range("strength"), Range("strengthY"), Range("strengthZ"),
                    Bool("separateAxes"), Float("frequency"), Bool("damping"), Int("octaves"),
                    Float("octaveMultiplier"), Float("octaveScale"), Int("quality"), Range("scrollSpeed"),
                    Range("remap"), Range("remapY"), Range("remapZ"), Bool("remapEnabled"),
                    Range("positionAmount"), Range("rotationAmount"), Range("sizeAmount")),
                Module("SizeBySpeedModule", 1, Range("curve"), Range("y"), Range("z"), V2("range"), Bool("separateAxes")),
                Module("RotationBySpeedModule", 1, Range("x"), Range("y"), Range("curve"), Bool("separateAxes"), V2("range")),
                Module("ColorBySpeedModule", 1, ColorRange("gradient"), V2("range")),
                Module("CollisionModule", 4, Int("type"), Int("collisionMode"), Float("colliderForce"),
                    Bool("multiplyColliderForceByParticleSize", 0), Bool("multiplyColliderForceByParticleSpeed", 0),
                    Bool("multiplyColliderForceByCollisionAngle"), List("m_Planes", Link("data", "Transform")),
                    Range("m_Dampen"), Range("m_Bounce"), Range("m_EnergyLossOnCollision"),
                    Float("minKillSpeed"), Float("maxKillSpeed"), Float("radiusScale"), LayerMask("collidesWith"),
                    Int("maxCollisionShapes"), Int("quality"), Float("voxelSize"), Bool("collisionMessages", 0),
                    Bool("collidesWithDynamic", 0), Bool("interiorCollisions")),
                Module("TriggerModule", 2, Int("inside"), Int("outside"), Int("enter"), Int("exit"),
                    Int("colliderQueryMode"), Float("radiusScale"), List("primitives", Link("data", "Component"))),
                Module("SubModule", 2, List("subEmitters", emitter)),
                Module("LightsModule", 1, Float("ratio"), Link("light", "Light"), Bool("randomDistribution", 0),
                    Bool("color", 0), Bool("range", 0), Bool("intensity", 0), Range("rangeCurve"),
                    Range("intensityCurve"), Int("maxLights")),
                Module("TrailModule", 1, Int("mode"), Float("ratio"), Range("lifetime"), Float("minVertexDistance"),
                    Int("textureMode"), V2("textureScale"), Int("ribbonCount"), Float("shadowBias"),
                    Bool("worldSpace", 0), Bool("dieWithParticles", 0), Bool("sizeAffectsWidth", 0),
                    Bool("sizeAffectsLifetime", 0), Bool("inheritParticleColor", 0), Bool("generateLightingData", 0),
                    Bool("splitSubEmitterRibbons", 0), Bool("attachRibbonsToTransform"),
                    ColorRange("colorOverLifetime"), Range("widthOverTrail"), ColorRange("colorOverTrail")),
                Module("CustomDataModule", 1, custom.ToArray())
            };
        }

        internal static Field[] RendererFields()
        {
            const int rendererFlags = 0x800000;
            Field Flag(string name, int flags = 0) => new("UInt8", name, 1, flags | 0x100, source: "bool");
            Field Tiling(string name) => Coordinates(name, "Vector4f", "xyzw")
                .WithFlags(rendererFlags | 1, descendants: rendererFlags | 1);
            Field Mode(string name) => new("UInt8", name, 1, source: "Enum");
            return new[] {
                Bool("m_Enabled", 1), Mode("m_CastShadows"), Flag("m_ReceiveShadows"), Flag("m_DynamicOccludee"),
                Flag("m_StaticShadowCaster", rendererFlags), Mode("m_MotionVectors"), Byte("m_LightProbeUsage"),
                Byte("m_ReflectionProbeUsage"), Byte("m_RayTracingMode"), Flag("m_RayTraceProcedural"),
                Flag("m_RayTracingAccelStructBuildFlagsOverride", rendererFlags),
                Byte("m_RayTracingAccelStructBuildFlags", rendererFlags),
                Flag("m_SmallMeshCulling", Align), new Field("unsigned int", "m_RenderingLayerMask", 4),
                Int("m_RendererPriority"), UShort("m_LightmapIndex", rendererFlags | 1),
                UShort("m_LightmapIndexDynamic", rendererFlags | 1),
                Tiling("m_LightmapTilingOffset"), Tiling("m_LightmapTilingOffsetDynamic"),
                List("m_Materials", Link("data", "Material")).WithFlags(0x20, descendants: 0x20),
                Group("m_StaticBatchInfo", "StaticBatchInfo", UShort("firstSubMesh"), UShort("subMeshCount"))
                    .WithFlags(1, descendants: 1),
                Link("m_StaticBatchRoot", "Transform", 1), Link("m_ProbeAnchor", "Transform"),
                Link("m_LightProbeVolumeOverride", "GameObject", Align), Int("m_SortingLayerID", rendererFlags | 1),
                new Field("SInt16", "m_SortingLayer", 2, 1), new Field("SInt16", "m_SortingOrder", 2, Align | 1)
            };
        }

        static Field[] ParticleRenderer()
        {
            const int rendererFlags = 0x800000;
            return RendererFields().Concat(new[] {
                UShort("m_RenderMode"), Byte("m_MeshDistribution"), Byte("m_SortMode"),
                Float("m_MinParticleSize"), Float("m_MaxParticleSize"), Float("m_CameraVelocityScale"),
                Float("m_VelocityScale"), Float("m_LengthScale"), Float("m_SortingFudge"),
                Float("m_NormalDirection"), Float("m_ShadowBias"), Int("m_RenderAlignment", rendererFlags),
                V3("m_Pivot"), V3("m_Flip"), Bool("m_EnableGPUInstancing", rendererFlags),
                Bool("m_ApplyActiveColorSpace", rendererFlags),
                Bool("m_AllowRoll", rendererFlags), Bool("m_FreeformStretching", rendererFlags),
                Bool("m_RotateWithStretchDirection", rendererFlags | Align),
                Bool("m_UseCustomVertexStreams", rendererFlags | Align), List("m_VertexStreams", Byte("data")),
                Bool("m_UseCustomTrailVertexStreams", rendererFlags | Align),
                List("m_TrailVertexStreams", Byte("data")).WithFlags(Align),
                Link("m_Mesh", "Mesh"), Link("m_Mesh1", "Mesh"), Link("m_Mesh2", "Mesh"), Link("m_Mesh3", "Mesh"),
                Float("m_MeshWeighting"), Float("m_MeshWeighting1"), Float("m_MeshWeighting2"),
                Float("m_MeshWeighting3"), Int("m_MaskInteraction", rendererFlags)
            }).ToArray();
        }
    }
}
