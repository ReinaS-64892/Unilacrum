// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
Shader "Unilacrum/Beacon" {
    Properties {
        _Color ("Color", Color) = (1, 1, 1, 1)
    }
    SubShader {
        Pass {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex BeaconPosition
            #pragma fragment BeaconColor

            float4x4 unity_ObjectToWorld;
            float4x4 unity_MatrixVP;
            float4 _Color;

            float4 BeaconPosition(float4 position : POSITION) : SV_POSITION {
                return mul(unity_MatrixVP, mul(unity_ObjectToWorld, position));
            }

            float4 BeaconColor() : SV_Target {
                return _Color;
            }
            ENDHLSL
        }
    }
}
