// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    // Only emit our own BRP programs for known built-in fallback names.
    // An authored shader of the same name takes precedence.
    static IEnumerable<Shader> BuiltinFallbacks(Shader[] inputs)
    {
        var names = inputs.Select(s => Quoted(s.Source, "Shader")).ToHashSet(StringComparer.Ordinal);
        int next = inputs.Length;
        foreach (var shader in inputs)
        {
            string fallback = Quoted(shader.Source, "Fallback");
            if (names.Contains(fallback)) continue;
            string name = fallback == "VertexLit" ? "Legacy Shaders/VertexLit" : fallback;
            if (name is not ("Unlit/Texture" or "Legacy Shaders/VertexLit") || !names.Add(name)) continue;

            bool lit = name == "Legacy Shaders/VertexLit";
            string source = $$"""
                Shader "{{name}}"
                Properties {
                    _MainTex ("Texture", 2D) = "white" {}
                    {{(lit ? "_Color (\"Color\", Color) = (1,1,1,1)" : "")}}
                }
                SubShader { Tags { "RenderType"="Opaque" } }
                """;
            string program = $$"""
                #include "UnityCG.cginc"
                UNITY_DECLARE_TEX2D(_MainTex);
                float4 _MainTex_ST;
                {{(lit ? "float4 _Color;" : "")}}
                struct InputVertex {
                    float4 pos : POSITION;
                    float2 uv : TEXCOORD0;
                    {{(lit ? "float3 normal : NORMAL;" : "")}}
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };
                struct OutputVertex {
                    float4 pos : SV_POSITION;
                    float2 uv : TEXCOORD0;
                    {{(lit ? "float4 color : COLOR0;" : "")}}
                    UNITY_VERTEX_OUTPUT_STEREO
                };
                OutputVertex vert(InputVertex v) {
                    UNITY_SETUP_INSTANCE_ID(v);
                    OutputVertex o;
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                    o.pos = UnityObjectToClipPos(v.pos);
                    o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                    {{(lit ? "o.color = _Color * float4(ShadeVertexLightsFull(v.pos, v.normal, 4, true), 1);" : "")}}
                    return o;
                }
                float4 frag(OutputVertex i) : SV_Target {
                    return UNITY_SAMPLE_TEX2D(_MainTex, i.uv){{(lit ? " * i.color" : "")}};
                }
                """;
            string mode = lit ? "Vertex" : "Always";
            var pass = new Pass("", mode, State("", $"Tags {{ \"LightMode\"=\"{mode}\" }}"), program);
            yield return new Shader($"AvatarShader.{next++}", source, Properties(source).ToArray(), [pass],
                AssetGuid: lit ? "e9091a529d116aaa1100e9994ea86742" : "17c3270fda7ef544cb876f3b9e92304a");
        }
    }
}
