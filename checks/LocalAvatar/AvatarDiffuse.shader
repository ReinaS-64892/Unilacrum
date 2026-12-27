// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
Shader "Unilacrum/AvatarDiffuse" {
    Properties {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _MainTex ("Diffuse", 2D) = "white" {}
    }
    SubShader {
        Pass {
            Name "BASE"
            Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex AvatarPosition
            #pragma fragment AvatarColor

            float4x4 unity_ObjectToWorld;
            float4x4 unity_MatrixVP;
            float4 _Color;
            float4 _MainTex_ST;
            Texture2D _MainTex;
            SamplerState sampler_MainTex;

            struct Varyings {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings AvatarPosition(float4 position : POSITION, float2 uv : TEXCOORD0) {
                Varyings output;
                output.position = mul(unity_MatrixVP, mul(unity_ObjectToWorld, position));
                output.uv = uv * _MainTex_ST.xy + _MainTex_ST.zw;
                return output;
            }

            float4 AvatarColor(Varyings input) : SV_Target {
                float4 color = _MainTex.Sample(sampler_MainTex, input.uv) * _Color;
                clip(color.a - 0.5);
                return color;
            }
            ENDHLSL
        }
    }
}
