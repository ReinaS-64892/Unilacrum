// SPDX-License-Identifier: AGPL-3.0-or-later
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class LilToon
{
    // An explicit preview for particle renderers in the local avatar compiler.
    // Batch our own unlit pass with the regular BRP passes and stereo variants.
    internal void PreviewParticleMaterial(string id, V mat)
    {
        const string key = "Unilacrum/ParticlePreview";
        if (!shaders.TryGetValue(key, out var shader))
        {
            const string properties = """
                Shader "Unilacrum/ParticlePreview"
                Properties {
                    _MainTex ("Texture", 2D) = "white" {}
                    _Color ("Color", Color) = (1,1,1,1)
                    _TintColor ("Tint", Color) = (1,1,1,1)
                    _SrcBlend ("Source", Float) = 5
                    _DstBlend ("Destination", Float) = 10
                    _BlendOp ("Blend", Float) = 0
                    _ZTest ("Depth comparison", Float) = 4
                    _ZWrite ("Depth write", Float) = 0
                    _Cull ("Cull", Float) = 0
                }
                SubShader { Tags { "Queue"="Transparent" "RenderType"="Transparent" } }
                """;
            const string state = """
                Tags { "LightMode"="ForwardBase" }
                Blend [_SrcBlend] [_DstBlend], One OneMinusSrcAlpha
                BlendOp [_BlendOp]
                Cull [_Cull]
                ZTest [_ZTest]
                ZWrite [_ZWrite]
                """;
            const string program = """
                #include "UnityCG.cginc"
                UNITY_DECLARE_TEX2D(_MainTex);
                float4 _MainTex_ST, _Color, _TintColor;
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
                    o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                    o.color = v.color * _Color * _TintColor;
                    return o;
                }
                float4 frag(Interpolators i) : SV_Target {
                    return i.color * UNITY_SAMPLE_TEX2D(_MainTex, i.uv);
                }
                """;
            var pass = new Pass("FORWARD", "ForwardBase", State("FORWARD", state), program);
            shader = new Shader($"AvatarShader.{shaders.Count}", properties, Properties(properties).ToArray(), [pass]);
            shaders.Add(key, shader);
        }
        AddMaterial(id, mat, shader);
    }
}
