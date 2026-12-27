// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
// Self-authored fixture for multiple programs, material state and UsePass.
Shader "Unilacrum/AvatarLayers" {
    Properties {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _MainTex ("Diffuse", 2D) = "white" {}
        _Mask ("Mask", 2D) = "white" {}
        _Monitor ("Monitor", 2D) = "black" {}
        _Gain ("Gain", Range(0, 1)) = 1
        _SrcBlend ("Source", Float) = 1
        _DstBlend ("Destination", Float) = 0
        _Ref ("Reference", Float) = 0
    }
    SubShader {
        Tags { "Queue" = "Transparent" }
        GrabPass { "_LayerBackdrop" }
        Pass {
            Name "LAYER"
            Tags { "LightMode" = "ForwardBase" }
            Blend [_SrcBlend] [_DstBlend]
            Stencil { Ref [_Ref] Comp Equal }
            HLSLPROGRAM
            #pragma target 4.0
            #pragma only_renderers d3d11
            #pragma vertex Position
            #pragma geometry EmitTriangle
            #pragma fragment Paint

            cbuffer Frame { float4x4 unity_MatrixVP; }
            cbuffer Draw { float4x4 unity_ObjectToWorld; }
            float4 _Color;
            float4 _Mask_ST;
            float _Gain;
            Texture2D _Mask;
            SamplerState sampler_Mask;
            Texture2D _Monitor;
            SamplerState sampler_Monitor;
            float4 _Monitor_ST;

            struct Vertex {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Vertex Position(float4 position : POSITION, float3 normal : NORMAL, float2 uv : TEXCOORD0) {
                Vertex v;
                v.position = mul(unity_MatrixVP, mul(unity_ObjectToWorld, position));
                v.uv = uv * _Mask_ST.xy + _Mask_ST.zw + normal.xy;
                return v;
            }

            [maxvertexcount(3)]
            void EmitTriangle(triangle Vertex input[3], inout TriangleStream<Vertex> output) {
                for (int i = 0; i < 3; ++i) output.Append(input[i]);
            }

            float4 Paint(Vertex v) : SV_Target {
                float2 uv = v.uv * _Monitor_ST.xy + _Monitor_ST.zw;
                return lerp(_Color, _Mask.Sample(sampler_Mask, v.uv), _Gain) + _Monitor.Sample(sampler_Monitor, uv);
            }
            ENDHLSL
        }
        UsePass "Unilacrum/AvatarDiffuse/BASE"
        Pass {
            Name "CAST"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ColorMask 0
            HLSLPROGRAM
            #pragma target 4.0
            #pragma only_renderers d3d11
            #pragma vertex Cast
            #pragma fragment Depth
            #pragma multi_compile_shadowcaster
            #pragma multi_compile UNITY_PASS_SHADOWCASTER
            cbuffer Frame { float4x4 unity_MatrixVP; }
            cbuffer Draw { float4x4 unity_ObjectToWorld; }
            // Only point-light shadows use the normal offset and mask.
            #if defined(SHADOWS_CUBE)
            float _Gain;
            Texture2D _Mask;
            SamplerState sampler_Mask;
            float4 Cast(float4 position : POSITION, float3 normal : NORMAL) : SV_POSITION {
                position.xyz += normal * (.001 * _Gain);
                return mul(unity_MatrixVP, mul(unity_ObjectToWorld, position));
            }
            float4 Depth(float4 position : SV_POSITION) : SV_Target {
                clip(_Mask.Sample(sampler_Mask, position.xy * .01).a - .5);
                return 0;
            }
            #else
            float4 Cast(float4 position : POSITION) : SV_POSITION {
                return mul(unity_MatrixVP, mul(unity_ObjectToWorld, position));
            }
            float4 Depth() : SV_Target { return 0; }
            #endif
            ENDHLSL
        }
    }
}
