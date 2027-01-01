// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Unilacrum.AssetBundle;
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    // Read declarations from the project's SDK. Never stage includes or compile GPU programs.
    internal void AndroidMaterial(string id, V material, string guid, string project)
    {
        var definition = AndroidShader.ForMaterial(guid);
        Shader Load(AndroidShader asset)
        {
            if (shaders.TryGetValue(asset.Key, out var existing)) return existing;
            string source;
            if (asset.File != null)
            {
                string expected = Path.Combine(project, "Packages", "com.vrchat.base", "Runtime", "VRCSDK",
                    "Sample Assets", "Shaders", "Mobile", $"VRChat-Mobile-{asset.File}.shader");
                string actual;
                try { actual = resolve(asset.Guid); }
                catch (KeyNotFoundException e) { throw new InvalidDataException($"Missing SDK shader {asset.Name} ({asset.Guid}).", e); }
                if (actual != expected || !File.Exists(actual))
                    throw new InvalidDataException($"Expected SDK shader {asset.Name} ({asset.Guid}) at {expected}.");
                source = Source(actual);
                string fallback = Quoted(source, "(?i:Fallback)");
                if (Quoted(source, "Shader") != asset.Name ||
                    fallback != asset.FallbackName ||
                    Regex.IsMatch(source, @"(?i)\b(?:UsePass|Dependency)\s+"""))
                    throw new InvalidDataException($"Unsupported SDK shader declaration or fallback for {asset.Name}.");
            }
            else
            {
                // Metadata only, from Shader.GetProperty* on the two built-in fallbacks.
                string extra = asset == AndroidShader.VertexLit ? """
                    _SpecColor ("Spec Color", Color) = (1,1,1,1)
                    _Emission ("Emissive Color", Color) = (0,0,0,0)
                    _Shininess ("Shininess", Range(0.01,1)) = 0.7
                    """ : "";
                source = $$"""
                    Properties {
                        _Color ("Main Color", Color) = (1,1,1,1)
                        {{extra}}
                        _MainTex ("Base (RGB)", 2D) = "white" {}
                    }
                    SubShader { Tags { "RenderType"="Opaque" } LOD {{(asset == AndroidShader.VertexLit ? 100 : 200)}} }
                    """;
            }

            var shader = new Shader(asset.Key, source, Properties(source).ToArray(), []);
            if (asset.File != null)
            {
                string[] expectedSlots = asset.File switch
                {
                    "BumpedDiffuse" => ["_MainTex", "_BumpMap"],
                    "MatCapLit" => ["_MainTex", "_MatCap"],
                    _ => ["_MainTex"]
                };
                if (!shader.Properties.Select(p => p["m_Name"].GetValue<string>()).SequenceEqual(expectedSlots) ||
                    shader.Properties.Any(p => p["m_Type"].GetValue<long>() != 4 ||
                        p["m_DefTexture"]["m_TexDim"].GetValue<long>() != 2))
                    throw new InvalidDataException($"Unexpected texture properties for {asset.Name}.");
            }
            var lod = Regex.Match(source, @"\bLOD\s+(\d+)");
            var keywords = AndroidKeywords(asset);
            scene.Roots.Single().AddSnapshot(new ObjectSnapshot(asset.Key, "Shader", [
                Text("name", asset.Name), Text("guid", asset.Guid), .. ShaderGuid(asset.Guid),
                F.Group("m_PropInfo", "SerializedProperties", [List("m_Props", "SerializedProperty", shader.Properties)]),
                AndroidTags(source), Int("m_LOD", lod.Success ? int.Parse(lod.Groups[1].Value) : 0),
                List("m_KeywordNames", "string", keywords.Select(k => Text("data", k))),
                List("m_KeywordFlags", "UInt8", keywords.Select(_ => UInt("data", 0))),
                Text("m_FallbackName", asset.FallbackName), List("passes", "Pass", [])]));
            shaders.Add(asset.Key, shader);
            return shader;
        }
        var direct = Load(definition);
        foreach (var dependency in definition.Dependencies()) Load(dependency);
        AddMaterial(id, material, direct);
    }

    static F AndroidTags(string source)
    {
        var tags = Tags(source)["tags"].Children.Select(entry =>
            entry["first"].GetValue<string>() == "Queue" ? Pair("QUEUE", entry["second"]) : entry);
        return F.Group("m_Tags", "SerializedTagMap", [List("tags", "pair",
            tags.OrderBy(t => t["first"].GetValue<string>(), StringComparer.Ordinal))]);
    }

    // Even with no programs Unity retains the keyword table, including fallback keywords.
    static string[] AndroidKeywords(AndroidShader shader)
    {
        string[] stereo = ["STEREO_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "STEREO_CUBEMAP_RENDER_ON"];
        string[] fog = ["FOG_LINEAR", "FOG_EXP", "FOG_EXP2"];
        string[] lighting = ["LIGHTMAP_ON", "LIGHTMAP_SHADOW_MIXING", "DIRLIGHTMAP_COMBINED"];
        string[] lights = ["POINT", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE", "UNITY_HDR_ON"];
        string[] shadows = ["SHADOWS_DEPTH", "SHADOWS_CUBE"];
        if (shader == AndroidShader.VertexLit)
            return [.. stereo, .. fog, "INSTANCING_ON", .. shadows, "POINT", "SPOT"];
        if (shader == AndroidShader.Diffuse)
            return [.. stereo, "INSTANCING_ON", .. fog, "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SHADOWMASK",
                "DYNAMICLIGHTMAP_ON", .. lighting, "SHADOWS_SCREEN", "VERTEXLIGHT_ON", .. lights, "EDITOR_VISUALIZATION", .. shadows];
        if (shader == AndroidShader.MobileDiffuse || shader.File == "BumpedDiffuse")
            return [.. stereo, "INSTANCING_ON", .. fog, "DIRECTIONAL", "LIGHTPROBE_SH", .. lighting, "VERTEXLIGHT_ON",
                "EDITOR_VISUALIZATION", "SHADOWS_SHADOWMASK", "DYNAMICLIGHTMAP_ON", "SHADOWS_SCREEN", .. shadows, .. lights];
        string[] forward = ["DIRECTIONAL", "LIGHTPROBE_SH", "DYNAMICLIGHTMAP_ON", .. lighting, "VERTEXLIGHT_ON", .. fog];
        string[] variants = shader.File == "MatCapLit" ? ["INSTANCING_ON", .. forward] : [.. forward, "INSTANCING_ON"];
        return [.. stereo, .. variants, "SHADOWS_SHADOWMASK", "SHADOWS_SCREEN", "EDITOR_VISUALIZATION", .. shadows, .. lights];
    }
}
