namespace Unilacrum.AssetBundle
{
    internal sealed partial class TypeTree
    {
        void Behaviour()
        {
            Pointer("GameObject", "m_GameObject", 0x41);
            Field("UInt8", "m_Enabled", 1, Align | 0x101);
        }

        void CullingMask() => Field("BitField", "m_CullingMask", 4, 0,
            () => Field("unsigned int", "m_Bits", 4, 0x400001), 2);

        void Camera()
        {
            Behaviour();
            Field("unsigned int", "m_ClearFlags", 4);
            Floats("m_BackGroundColor", "rgba");
            Field("int", "m_projectionMatrixMode", 4);
            Field("int", "m_GateFitMode", 4, Align);
            Field("int", "m_Iso", 4);
            Field("float", "m_ShutterSpeed", 4);
            Field("float", "m_Aperture", 4);
            Field("float", "m_FocusDistance", 4);
            Field("float", "m_FocalLength", 4, 0x800000);
            Field("int", "m_BladeCount", 4);
            Floats("m_Curvature", "xy");
            Field("float", "m_BarrelClipping", 4);
            Field("float", "m_Anamorphism", 4);
            Floats("m_SensorSize", "xy");
            Floats("m_LensShift", "xy");
            Field("Rectf", "m_NormalizedViewPortRect", 16, 0, () =>
            {
                foreach (var name in new[] { "x", "y", "width", "height" }) Field("float", name, 4);
            }, 2);
            Field("float", "near clip plane", 4);
            Field("float", "far clip plane", 4);
            Field("float", "field of view", 4, 0x800000);
            Field("bool", "orthographic", 1, Align);
            Field("float", "orthographic size", 4);
            Field("float", "m_Depth", 4);
            CullingMask();
            Field("int", "m_RenderingPath", 4, 0x800000);
            Pointer("RenderTexture", "m_TargetTexture");
            Field("int", "m_TargetDisplay", 4, 0x800000);
            Field("int", "m_TargetEye", 4);
            Field("bool", "m_HDR", 1);
            Field("bool", "m_AllowMSAA", 1);
            Field("bool", "m_AllowDynamicResolution", 1, 0x800000);
            Field("bool", "m_ForceIntoRT", 1);
            Field("bool", "m_OcclusionCulling", 1, Align);
            Field("float", "m_StereoConvergence", 4);
            Field("float", "m_StereoSeparation", 4);
        }

        void Light()
        {
            Behaviour();
            Field("int", "m_Type", 4);
            Floats("m_Color", "rgba");
            foreach (var name in new[] { "Intensity", "Range", "SpotAngle", "InnerSpotAngle", "CookieSize" })
                Field("float", "m_" + name, 4);
            Field("ShadowSettings", "m_Shadows", 93, Variable, () =>
            {
                Field("int", "m_Type", 4);
                Field("int", "m_Resolution", 4);
                Field("int", "m_CustomResolution", 4);
                foreach (var name in new[] { "Strength", "Bias", "NormalBias", "NearPlane" })
                    Field("float", "m_" + name, 4);
                Field("Matrix4x4f", "m_CullingMatrixOverride", 64, 0, () =>
                {
                    for (int i = 0; i < 16; i++) Field("float", $"e{i / 4}{i % 4}", 4);
                });
                Field("bool", "m_UseCullingMatrixOverride", 1, Align);
            });
            Pointer("Texture", "m_Cookie");
            Field("bool", "m_DrawHalo", 1, Align);
            Field("LightBakingOutput", "m_BakingOutput", 17, Variable, () =>
            {
                Field("int", "probeOcclusionLightIndex", 4);
                Field("int", "occlusionMaskChannel", 4);
                Field("LightmapBakeMode", "lightmapBakeMode", 8, 0, () =>
                {
                    Field("int", "lightmapBakeType", 4);
                    Field("int", "mixedLightingMode", 4);
                });
                Field("bool", "isBaked", 1, Align);
            }, 2);
            Pointer("Flare", "m_Flare");
            Field("int", "m_RenderMode", 4);
            CullingMask();
            Field("unsigned int", "m_RenderingLayerMask", 4);
            Field("int", "m_Lightmapping", 4);
            Field("int", "m_LightShadowCasterMode", 4);
            Floats("m_AreaSize", "xy");
            Field("float", "m_BounceIntensity", 4);
            Field("float", "m_ColorTemperature", 4);
            Field("bool", "m_UseColorTemperature", 1, Align);
            Floats("m_BoundingSphereOverride", "xyzw");
            Field("bool", "m_UseBoundingSphereOverride", 1);
            Field("bool", "m_UseViewFrustumForShadowCasterCull", 1);
            Field("bool", "m_ForceVisible", 1, Align);
            Field("int", "m_LightUnit", 4);
            Field("float", "m_LuxAtDistance", 4);
            Field("bool", "m_EnableSpotReflector", 1, Align);
        }
    }
}
