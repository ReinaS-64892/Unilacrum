// SPDX-License-Identifier: AGPL-3.0-or-later
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    internal void PreviewParticleMaterial(string id, V mat) => Preview(id, mat, true);
    internal void PreviewSurfaceMaterial(string id, V mat) => Preview(id, mat, false);

    // Batch an opt-in preview with the regular BRP passes and stereo variants.
    // Only fixed property names and our own HLSL can enter the compiler here.
    internal void MobileAdditive(string id, V mat) => Preview(id, mat, true, additive: true);

    void Preview(string id, V mat, bool particles, bool additive = false)
    {
        var saved = mat["m_SavedProperties"];
        V? Property(string group, string name) => saved.Values(group).SingleOrDefault()?.Items
            .SelectMany(item => item.Entries).FirstOrDefault(p => p.Key.Scalar == name).Value;
        float Setting(string name) => Property("m_Floats", name) is { } value ? Real(value.Scalar) : 0;
        bool IsBound(string name) => Property("m_TexEnvs", name) is { } slot &&
            slot["m_Texture"]["fileID"].Scalar != "0";
        string textureName = !particles && !IsBound("_MainTex") && IsBound("_BaseMap") ? "_BaseMap" : "_MainTex";
        string colorName = !particles && Property("m_Colors", "_Color") == null &&
            Property("m_Colors", "_BaseColor") != null ? "_BaseColor" : "_Color";
        string renderType = mat.Values("stringTagMap").SingleOrDefault() is { } tags ? Value(tags, "RenderType") : "";
        int queue = Number(mat, "m_CustomRenderQueue", -1);
        bool cutout = !particles && (renderType == "TransparentCutout" || queue == 2450 ||
            Setting("_Mode") == 1 || Setting("_AlphaClip") == 1);
        bool transparent = particles || !cutout && (queue > 2500 || renderType == "Transparent" ||
            Setting("_Surface") == 1 || Setting("_Mode") >= 2 || Setting("_DstBlend") > 0);
        string mode = cutout ? "TransparentCutout" : transparent ? "Transparent" : "Opaque";
        string key = additive ? "Unilacrum/MobileParticleAdditive" : particles ? "Unilacrum/ParticlePreview" : $"Unilacrum/SurfacePreview/{mode}{textureName}{colorName}";
        if (!shaders.TryGetValue(key, out var shader))
        {
            string properties = $$"""
                Shader "{{key}}"
                Properties {
                    {{textureName}} ("Texture", 2D) = "white" {}
                    {{colorName}} ("Color", Color) = (1,1,1,1)
                    _TintColor ("Tint", Color) = (1,1,1,1)
                    _Cutoff ("Alpha cutoff", Float) = 0.5
                    _SrcBlend ("Source", Float) = {{(transparent ? 5 : 1)}}
                    _DstBlend ("Destination", Float) = {{(transparent ? 10 : 0)}}
                    _BlendOp ("Blend", Float) = 0
                    _ZTest ("Depth comparison", Float) = 4
                    _ZWrite ("Depth write", Float) = {{(transparent ? 0 : 1)}}
                    _Cull ("Cull", Float) = {{(particles ? 0 : 2)}}
                }
                SubShader { Tags { "Queue"="{{(cutout ? "AlphaTest" : transparent ? "Transparent" : "Geometry")}}" "RenderType"="{{mode}}" } }
                """;
            const string state = """
                Tags { "LightMode"="ForwardBase" }
                Blend [_SrcBlend] [_DstBlend], One OneMinusSrcAlpha
                BlendOp [_BlendOp]
                Cull [_Cull]
                ZTest [_ZTest]
                ZWrite [_ZWrite]
                """;
            string program = $$"""
                #include "UnityCG.cginc"
                UNITY_DECLARE_TEX2D({{textureName}});
                float4 {{textureName}}_ST, {{colorName}}, _TintColor;
                float _Cutoff;
                struct Vertex {
                    float4 position : POSITION;
                    float4 color : COLOR;
                    float2 uv : TEXCOORD0;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };
                struct Interpolators {
                    float4 position : SV_POSITION;
                    float4 color : COLOR;
                    float2 uv : TEXCOORD0;
                    UNITY_VERTEX_OUTPUT_STEREO
                };
                Interpolators vert(Vertex v) {
                    UNITY_SETUP_INSTANCE_ID(v);
                    Interpolators o;
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                    o.position = UnityObjectToClipPos(v.position);
                    o.uv = v.uv * {{textureName}}_ST.xy + {{textureName}}_ST.zw;
                    o.color = {{(particles ? "v.color * _TintColor * " : "")}}{{colorName}};
                    return o;
                }
                float4 frag(Interpolators i) : SV_Target {
                    float4 result = i.color * UNITY_SAMPLE_TEX2D({{textureName}}, i.uv);
                    {{(cutout ? "clip(result.a - _Cutoff);" : "")}}
                    return result;
                }
                """;
            var pass = new Pass("FORWARD", "ForwardBase", State("FORWARD", additive
                ? "Tags { \"LightMode\"=\"ForwardBase\" }\nBlend SrcAlpha One\nZWrite Off\nCull Off"
                : state), program);
            shader = new Shader($"AvatarShader.{shaders.Count}", properties, Properties(properties).ToArray(), [pass]);
            shaders.Add(key, shader);
        }
        AddMaterial(id, mat, shader, colorName);
    }
}
