// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Linq;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using static Unilacrum.AssetBundle.TypeTree;

namespace Unilacrum.AssetBundle
{
    // FBX lenses and lights use the same player records as full Editor snapshots.
    internal sealed partial class ComponentLayout
    {
        static Field Enabled() => new("UInt8", "m_Enabled", 1, Align | 0x101, source: "bool");

        static Field[] Camera() => new[] {
            Enabled(), new Field("unsigned int", "m_ClearFlags", 4, source: "Enum"), Color("m_BackGroundColor"),
            Int("m_projectionMatrixMode"), new Field("int", "m_GateFitMode", 4, Align), Int("m_Iso"),
            Float("m_ShutterSpeed"), Float("m_Aperture"), Float("m_FocusDistance"), Float("m_FocalLength").WithFlags(0x800000),
            Int("m_BladeCount"), V2("m_Curvature"), Float("m_BarrelClipping"), Float("m_Anamorphism"),
            V2("m_SensorSize"), V2("m_LensShift"),
            new Field("Rectf", "m_NormalizedViewPortRect", 16, version: 2, source: "Rect",
                members: new[] { Float("x"), Float("y"), Float("width"), Float("height") }),
            Float("near clip plane"), Float("far clip plane"), Float("field of view").WithFlags(0x800000), Bool("orthographic"),
            Float("orthographic size"), Float("m_Depth"), LayerMask("m_CullingMask"), EnumValue("m_RenderingPath").WithFlags(0x800000),
            Link("m_TargetTexture", "RenderTexture"), Int("m_TargetDisplay", 0x800000), Int("m_TargetEye"),
            Bool("m_HDR", 0), Bool("m_AllowMSAA", 0), Bool("m_AllowDynamicResolution", 0x800000), Bool("m_ForceIntoRT", 0),
            Bool("m_OcclusionCulling"), Float("m_StereoConvergence"), Float("m_StereoSeparation")
        };

        static Field[] Light() => new[] {
            Enabled(), EnumValue("m_Type"), Color("m_Color"), Float("m_Intensity"), Float("m_Range"),
            Float("m_SpotAngle"), Float("m_InnerSpotAngle"), Float("m_CookieSize"),
            Group("m_Shadows", "ShadowSettings",
                EnumValue("m_Type"), EnumValue("m_Resolution"), Int("m_CustomResolution"),
                Float("m_Strength"), Float("m_Bias"), Float("m_NormalBias"), Float("m_NearPlane"),
                Group("m_CullingMatrixOverride", "Matrix4x4f",
                    Enumerable.Range(0, 16).Select(i => Float($"e{i / 4}{i % 4}")).ToArray()),
                Bool("m_UseCullingMatrixOverride")),
            Link("m_Cookie", "Texture"), Bool("m_DrawHalo"),
            Group("m_BakingOutput", "LightBakingOutput", 2,
                Int("probeOcclusionLightIndex"), Int("occlusionMaskChannel"),
                Group("lightmapBakeMode", "LightmapBakeMode",
                    EnumValue("lightmapBakeType"), EnumValue("mixedLightingMode")), Bool("isBaked")),
            Link("m_Flare", "Flare"), EnumValue("m_RenderMode"), LayerMask("m_CullingMask"),
            new Field("unsigned int", "m_RenderingLayerMask", 4), EnumValue("m_Lightmapping"),
            Int("m_LightShadowCasterMode"), V2("m_AreaSize"), Float("m_BounceIntensity"),
            Float("m_ColorTemperature"), Bool("m_UseColorTemperature"),
            Coordinates("m_BoundingSphereOverride", "Vector4f", "xyzw"), Bool("m_UseBoundingSphereOverride", 0),
            Bool("m_UseViewFrustumForShadowCasterCull", 0), Bool("m_ForceVisible"),
            Int("m_LightUnit"), Float("m_LuxAtDistance"), Bool("m_EnableSpotReflector")
        };
    }
}
