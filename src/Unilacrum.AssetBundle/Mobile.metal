// SPDX-License-Identifier: AGPL-3.0-or-later
#include <metal_stdlib>
using namespace metal;

struct Interpolators {
    float4 position [[position]];
    float2 uv [[user(TEXCOORD0)]];
    float3 light [[user(TEXCOORD1)]];
};

#if VERTEX_STAGE
struct Input {
    float4 position [[attribute(0)]];
#if TOON_LIT
    float4 color [[attribute(1)]];
#else
    float3 normal [[attribute(1)]];
#endif
    float2 uv [[attribute(2)]];
};

struct Globals {
    float4x4 objectToWorld;
    float4x4 viewProjection;
    float4 uvTransform;
    float4 lightPosition;
    float4 lightColor;
    float4 shRed;
    float4 shGreen;
    float4 shBlue;
#if !TOON_LIT
    float4x4 worldToObject;
#endif
};

vertex Interpolators xlatMtlMain(Input input [[stage_in]], constant Globals& g [[buffer(0)]]) {
    Interpolators output;
    float4 world = g.objectToWorld * input.position;
    output.position = g.viewProjection * world;
    output.uv = input.uv * g.uvTransform.xy + g.uvTransform.zw;
    float3 ambient = max(float3(0.0f), float3(g.shRed.w, g.shGreen.w, g.shBlue.w));
    float3 direction = g.lightPosition.xyz - world.xyz * g.lightPosition.w;
#if TOON_LIT
    float3 direct = dot(direction, direction) > 0.0f ? g.lightColor.rgb : ambient * 0.2f;
    output.light = input.color.rgb * (ambient + direct);
#else
    float3 normal = (float4(input.normal, 0.0f) * g.worldToObject).xyz;
    float scale = rsqrt(max(dot(normal, normal) * dot(direction, direction), 1e-12f));
    output.light = ambient + g.lightColor.rgb * saturate(dot(normal, direction) * scale);
#endif
    return output;
}
#else
fragment float4 xlatMtlMain(Interpolators input [[stage_in]],
                            texture2d<float> albedo [[texture(0)]], sampler filtering [[sampler(0)]]) {
    return float4(albedo.sample(filtering, input.uv).rgb * input.light, 1.0f);
}
#endif
