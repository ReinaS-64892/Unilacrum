// SPDX-License-Identifier: AGPL-3.0-or-later
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    // SceneMaterial carries the metallic workflow's smoothness, main map,
    // normal map and emission. Compile the BRP forward and shadow entry points.
    internal void StandardMaterial(SceneMaterial material, V fields)
        => StandardMaterial(material.Id, fields, material.IsTransparent, material.NormalScale.HasValue, material.EmitsLight, false);

    // Local Test maps the mobile metallic workflow to BRP forward lighting.
    // Only fixed feature switches enter the program, never project shader text.
    internal void MobileStandardLite(string id, V fields)
    {
        var saved = fields["m_SavedProperties"];
        bool Bound(string name) => saved.Values("m_TexEnvs").SingleOrDefault()?.Items
            .SelectMany(item => item.Values(name)).Any(slot => slot["m_Texture"]["fileID"].Scalar != "0") == true;
        bool emit = saved.Values("m_Floats").SingleOrDefault()?.Items.SelectMany(item => item.Values("_EnableEmission"))
            .Any(value => Real(value.Scalar) != 0) == true;
        StandardMaterial(id, fields, false, Bound("_BumpMap"), emit, Bound("_MetallicGlossMap"));
    }

    void StandardMaterial(string id, V fields, bool fade, bool normal, bool emit, bool metallicMap)
    {
        string flags = (normal ? "#define _NORMALMAP 1\n" : "") +
            (emit ? "#define _EMISSION 1\n" : "") +
            (metallicMap ? "#define _METALLICGLOSSMAP 1\n" : "") +
            (fade ? "#define _ALPHABLEND_ON 1\n" : "");
        string key = "standard:" + flags;
        if (!shaders.TryGetValue(key, out var shader))
        {
            string source = $$"""
                Shader "Standard"
                Properties {
                    _MainTex ("Albedo", 2D) = "white" {}
                    _Color ("Color", Color) = (1,1,1,1)
                    _Metallic ("Metallic", Range(0,1)) = 0
                    _Glossiness ("Smoothness", Range(0,1)) = 0.5
                    _BumpScale ("Normal scale", Float) = 1
                    [Normal] _BumpMap ("Normal", 2D) = "bump" {}
                    _EmissionMap ("Emission", 2D) = "white" {}
                    [HDR] _EmissionColor ("Emission color", Color) = (0,0,0,1)
                    _MetallicGlossMap ("Metallic", 2D) = "white" {}
                    _GlossMapScale ("Smoothness scale", Float) = 1
                    _OcclusionMap ("Occlusion", 2D) = "white" {}
                    _OcclusionStrength ("Occlusion strength", Float) = 1
                    _Cutoff ("Alpha cutoff", Range(0,1)) = 0.5
                }
                SubShader { Tags { "Queue"="{{(fade ? "Transparent" : "Geometry")}}" "RenderType"="{{(fade ? "Transparent" : "Opaque")}}" } }
                """;
            Pass StandardPass(string name, string mode, string entry, string state)
            {
                string header = mode == "ShadowCaster" ? "UnityStandardShadow" : "UnityStandardCoreForward";
                string program = flags + $$"""
                    #define UNITY_SETUP_BRDF_INPUT MetallicSetup
                    #define vert{{entry}} vert
                    #define frag{{entry}} frag
                    #include "{{header}}.cginc"
                    """;
                return new Pass(name, mode, State(name, "Tags { \"LightMode\"=\"" + mode + "\" }\n" + state), program, VertexLights: true, Shadows: true);
            }
            shader = new Shader($"AvatarShader.{shaders.Count}", source, Properties(source).ToArray(), [
                StandardPass("FORWARD", "ForwardBase", "Base", fade ?
                    "Blend SrcAlpha OneMinusSrcAlpha, SrcAlpha OneMinusSrcAlpha\nZWrite Off" : ""),
                StandardPass("FORWARD_DELTA", "ForwardAdd", "Add", "ZWrite Off\n" +
                    (fade ? "Blend SrcAlpha One, SrcAlpha One" : "Blend One One, One One")),
                StandardPass("ShadowCaster", "ShadowCaster", "ShadowCaster", "")],
                AssetGuid: "65df84028e671ab45a8d627525c43364");
            shaders.Add(key, shader);
        }
        AddMaterial(id, fields, shader);
    }
}
