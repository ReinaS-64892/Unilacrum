// SPDX-License-Identifier: AGPL-3.0-or-later
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class LilToon
{
    // Use the MIT-licensed BRP include already supplied to the compiler.
    // Only known keywords can reach the preprocessor from a material.
    internal bool TryStandardParticles(string id, V mat)
    {
        var saved = mat.Values("m_ValidKeywords").SingleOrDefault()?.Items.Select(i => i.Scalar)
            ?? mat.Values("m_ShaderKeywords").SingleOrDefault()?.Scalar.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            ?? [];
        var keywords = saved.ToHashSet(StringComparer.Ordinal);
        if (keywords.Contains("EFFECT_BUMP") || keywords.Contains("_DISTORTION_ON")) return false;
        string[] supported = ["_ALPHATEST_ON", "_ALPHABLEND_ON", "_ALPHAPREMULTIPLY_ON", "_ALPHAMODULATE_ON",
            "_ALPHAOVERLAY_ON", "_COLOROVERLAY_ON", "_COLORCOLOR_ON", "_COLORADDSUBDIFF_ON",
            "_EMISSION", "_FADING_ON", "_REQUIRE_UV2", "_FLIPBOOK_BLENDING"];
        string[] flags = supported.Where(keywords.Contains).ToArray();
        string key = "particles:unlit:" + string.Join(" ", flags);
        if (!shaders.TryGetValue(key, out var shader))
        {
            const string source = """
                Shader "Particles/Standard Unlit"
                Properties {
                    _MainTex ("Texture", 2D) = "white" {}
                    _Color ("Color", Color) = (1,1,1,1)
                    _Cutoff ("Cutoff", Range(0,1)) = 0.5
                    _EmissionMap ("Emission", 2D) = "white" {}
                    [HDR] _EmissionColor ("Emission color", Color) = (0,0,0,1)
                    _Mode ("Mode", Float) = 0
                    _ColorMode ("Color mode", Float) = 0
                    _FlipbookMode ("Flipbook", Float) = 0
                    _EmissionEnabled ("Emission enabled", Float) = 0
                    _ColorAddSubDiff ("Color operation", Vector) = (0,0,0,0)
                    _CameraFadingEnabled ("Camera fading", Float) = 0
                    _CameraFadeParams ("Camera fade", Vector) = (0,0,0,0)
                    _SoftParticlesEnabled ("Soft particles", Float) = 0
                    _SoftParticleFadeParams ("Soft particle fade", Vector) = (0,0,0,0)
                    _BlendOp ("Operation", Float) = 0
                    _SrcBlend ("Source", Float) = 1
                    _DstBlend ("Destination", Float) = 0
                    _ZWrite ("Depth write", Float) = 1
                    _Cull ("Cull", Float) = 2
                }
                SubShader { Tags { "RenderType"="Opaque" "IgnoreProjector"="True" } }
                Fallback "VertexLit"
                """;
            const string state = """
                Tags { "LightMode"="ForwardBase" }
                Blend [_SrcBlend] [_DstBlend], [_SrcBlend] [_DstBlend]
                BlendOp [_BlendOp], [_BlendOp]
                Cull [_Cull]
                ZWrite [_ZWrite]
                ColorMask RGB
                """;
            string program = string.Concat(flags.Select(k => "#define " + k + " 1\n")) + """
                #include "UnityCG.cginc"
                #define vert particleSurfaceVertex
                #include "UnityStandardParticles.cginc"
                #undef vert
                void vert(appdata_particles v, out VertexOutput o) { vertParticleUnlit(v, o); }
                half4 frag(VertexOutput i) : SV_Target { return fragParticleUnlit(i); }
                """;
            var pass = new Pass("FORWARD", "ForwardBase", State("FORWARD", state), program);
            shader = new Shader($"AvatarShader.{shaders.Count}", source, Properties(source).ToArray(), [pass],
                AssetGuid: "8f718c010c86e9241a1487880427c6be");
            shaders.Add(key, shader);
        }
        AddMaterial(id, mat, shader);
        return true;
    }
}
