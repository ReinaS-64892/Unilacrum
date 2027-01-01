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
                    "Sample Assets", "Shaders", "Mobile", asset.RelativeFile);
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
            if (asset.File != null) ValidateAndroidProperties(asset, shader.Properties);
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
        // Stripping removes the passes that normally supply the material keyword filter.
        AddMaterial(id, material, direct, retainedKeywords: AndroidKeywords(definition));
    }

    internal static Dictionary<string,int> AndroidProperties(AndroidShader asset)
    {
        // The client shader must accept every serialized property with the same type.
        var expected = new Dictionary<string, int> { ["_MainTex"] = 4 };
        void Add(int type, params string[] names)
        {
            foreach (string name in names) expected.Add(name, type);
        }
        if (asset == AndroidShader.StandardLite)
        {
            Add(4, "_MetallicGlossMap", "_BumpMap", "_OcclusionMap", "_EmissionMap", "_DetailMask",
                "_DetailAlbedoMap", "_DetailNormalMap");
            Add(0, "_Color", "_EmissionColor");
            Add(2, "_BumpScale", "_UVSec", "_DetailNormalMapScale", "_SpecularHighlights",
                "_GlossyReflections", "_EnableGeometricSpecularAA", "_LightmapType", "_Bicubic");
            Add(3, "_Metallic", "_Glossiness", "_OcclusionStrength", "_SpecularAAScreenSpaceVariance",
                "_SpecularAAThreshold");
        }
        else if (asset == AndroidShader.ToonStandard)
        {
            Add(4, "_Ramp", "_BumpMap", "_MetallicMap", "_GlossMap", "_Matcap", "_MatcapMask", "_EmissionMap",
                "_OcclusionMap", "_DetailMask", "_DetailAlbedoMap", "_DetailNormalMap", "_HueShiftMask", "_ColorMask", "_AudioLinkMask");
            Add(0, "_Color", "_RimColor", "_EmissionColor", "_ColorMaskColor1", "_ColorMaskColor2", "_ColorMaskColor3", "_ColorMaskColor4", "_ALTint");
            Add(2, "_Culling", "_MetallicMapChannel", "_GlossMapChannel", "_MatcapMaskChannel", "_MatcapType", "_EmissionUV",
                "_OcclusionMapChannel", "_DetailMode", "_DetailMaskChannel", "_DetailUV", "_HueShiftMaskChannel", "_ColorMaskBlendMode",
                "_AudioLinkMode", "_ALBlendMode", "_ALMaskUVChannel", "_ALMaskByEmission", "_ALMaskChannel", "_ALBand",
                "_ALEffectUseMask", "_ALEffectMaskChannel", "_ALEffectUVChannel", "_ALScrollCenterOut", "_ALEnableFallback",
                "_VertexColor", "_LimitBrightness", "_BumpScale", "_RimEnvironmental", "_DetailNormalMapScale",
                "_ALRimMaskSmoothing", "_ALScrollScale", "_ALFallbackSpeed");
            Add(3, "_ShadowBoost", "_ShadowAlbedo", "_MinBrightness", "_MetallicStrength", "_GlossStrength", "_Reflectance",
                "_SpecularSharpness", "_MatcapStrength", "_RimAlbedoTint", "_RimIntensity", "_RimRange", "_RimSharpness",
                "_EmissionStrength", "_OcclusionStrength", "_HueShift", "_DetailHueShift", "_EmissionHueShift",
                "_ColorMaskEmissionStrength1", "_ColorMaskEmissionStrength2", "_ColorMaskEmissionStrength3", "_ColorMaskEmissionStrength4",
                "_ALIntensity", "_ALRimMaskStrength", "_ALSmoothing", "_ALBarSmoothing");
        }
        else if (asset.File == "BumpedDiffuse") Add(4, "_BumpMap");
        else if (asset.File == "MatCapLit") Add(4, "_MatCap");
        return expected;
    }

    static void ValidateAndroidProperties(AndroidShader asset, F[] properties)
    {
        var expected = AndroidProperties(asset);
        foreach (var property in properties)
        {
            string name = property["m_Name"].GetValue<string>();
            if (!expected.Remove(name, out int type) || property["m_Type"].GetValue<long>() != type ||
                (type == 4 && property["m_DefTexture"]["m_TexDim"].GetValue<long>() != 2))
                throw new InvalidDataException($"Unexpected property {name} for {asset.Name}.");
        }
        if (expected.Count != 0)
            throw new InvalidDataException($"Missing properties for {asset.Name}: {string.Join(", ", expected.Keys)}.");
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
        if (shader == AndroidShader.ToonStandard)
            return [.. stereo, .. fog, "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SHADOWMASK", "DYNAMICLIGHTMAP_ON",
                .. lighting, "SHADOWS_SCREEN", "VERTEXLIGHT_ON", "USE_SPECULAR", "USE_MATCAP", "USE_DETAIL_MAPS",
                "USE_NORMAL_MAPS", "USE_OCCLUSION_MAP", "USE_AUDIOLINK", .. lights, .. shadows, "INSTANCING_ON", "EDITOR_VISUALIZATION"];
        if (shader == AndroidShader.StandardLite)
            return [.. stereo, "_DETAIL", "INSTANCING_ON", .. fog, "DIRECTIONAL", "LIGHTPROBE_SH",
                "LIGHTMAP_ON", "DIRLIGHTMAP_COMBINED", "VERTEXLIGHT_ON", "_SPECULARHIGHLIGHTS_OFF",
                "_GLOSSYREFLECTIONS_OFF", "_MONOSH_SPECULAR", "_MONOSH_NOSPECULAR", "_ENABLE_GEOMETRIC_SPECULAR_AA",
                "_EMISSION", "DISABLE_VERTEX_COLORING", "EDITOR_VISUALIZATION", "SHADOWS_SHADOWMASK",
                "DYNAMICLIGHTMAP_ON", "LIGHTMAP_SHADOW_MIXING", "SHADOWS_SCREEN", .. shadows, .. lights];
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
