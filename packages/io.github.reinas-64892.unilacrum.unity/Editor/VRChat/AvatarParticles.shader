// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
Shader "Unilacrum/AvatarParticles" {
    Properties {
        _MainTex ("Sheet", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _ColorMode ("Color mode", Float) = 0
        _Mode ("Render mode", Float) = 2
        _Cutoff ("Alpha threshold", Float) = 0.5
        _FlipbookMode ("Flipbook mode", Float) = 0
        _EmissionEnabled ("Emission", Float) = 0
        _EmissionColor ("Glow", Color) = (0,0,0,0)
        _EmissionMap ("Emission mask", 2D) = "white" {}
        _CameraFadingEnabled ("Camera fading", Float) = 0
        _CameraNearFadeDistance ("Start", Float) = 0
        _CameraFarFadeDistance ("End", Float) = 1
        _SrcBlend ("Source blend", Float) = 5
        _DstBlend ("Destination blend", Float) = 10
        _BlendOp ("Blend operation", Float) = 0
        _Cull ("Culling", Float) = 0
        _ZWrite ("Depth write", Float) = 0
    }
    SubShader {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Pass {
            Name "PARTICLES"
            BlendOp [_BlendOp]
            Blend [_SrcBlend] [_DstBlend]
            Cull [_Cull]
            ZWrite [_ZWrite]
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11 glcore vulkan
            #pragma vertex Position
            #pragma fragment Pixel
            float4x4 unity_ObjectToWorld;
            float4x4 unity_MatrixVP;
            float4 _MainTex_ST, _Color, _EmissionColor;
            float _Mode, _Cutoff;
            float _EmissionEnabled, _ColorMode;
            float _CameraFadingEnabled, _CameraNearFadeDistance, _CameraFarFadeDistance;
            Texture2D _MainTex, _EmissionMap;
            SamplerState sampler_MainTex, sampler_EmissionMap;

            struct Vertex {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 tint : COLOR;
            };
            Vertex Position(float4 vertex : POSITION, float2 uv : TEXCOORD0, float4 tint : COLOR) {
                Vertex output;
                output.position = mul(unity_MatrixVP, mul(unity_ObjectToWorld, vertex));
                output.uv = uv * _MainTex_ST.xy + _MainTex_ST.zw;
                output.tint = tint;
                if (_CameraFadingEnabled > 0.5) {
                    float span = max(0.0001, _CameraFarFadeDistance - _CameraNearFadeDistance);
                    output.tint.a *= saturate((output.position.w - _CameraNearFadeDistance) / span);
                }
                return output;
            }
            float Peak(float3 rgb) { return max(rgb.r, max(rgb.g, rgb.b)); }
            float4 Pixel(Vertex input) : SV_Target {
                float4 texel = _MainTex.Sample(sampler_MainTex, input.uv) * _Color;
                if (_Mode == 1) clip(texel.a * input.tint.a - _Cutoff);
                float3 rgb = texel.rgb * input.tint.rgb;
                // Keep the sheet's brightness with the particle's hue and saturation.
                if (_ColorMode == 4)
                    rgb = input.tint.rgb * (Peak(texel.rgb) / max(0.0001, Peak(input.tint.rgb)));
                if (_EmissionEnabled > 0.5)
                    rgb += _EmissionMap.Sample(sampler_EmissionMap, input.uv).rgb * _EmissionColor.rgb;
                return float4(rgb, texel.a * input.tint.a);
            }
            ENDHLSL
        }
    }
}
