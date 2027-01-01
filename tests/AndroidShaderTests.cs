// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;
using Xunit;
using static Unilacrum.ComponentValue;

public sealed partial class AvatarPrefabTests
{
    [Fact]
    public void AndroidToonStandardUsesNestedSdkShaderAndKeepsLocalFeatures()
    {
        var mobile = Path.Combine(assets,"Packages","com.vrchat.base","Runtime","VRCSDK","Sample Assets","Shaders","Mobile");
        Directory.CreateDirectory(Path.Combine(mobile,"ToonStandard"));
        var toon = AndroidShader.ToonStandard;
        var diffuse = AndroidShader.MobileDiffuse;
        string PathFor(string guid) => Path.Combine(mobile,AndroidShader.ForMaterial(guid).RelativeFile);
        Assert.Equal(Path.Combine(mobile,"ToonStandard/ToonStandard.shader"),PathFor(toon.Guid));
        string Fixture(AndroidShader asset)
        {
            var declarations = ShaderLabCompiler.AndroidProperties(asset).Select(p => p.Key + " (\"Test\", " + (p.Value switch
            {
                0 => "Color) = (1,1,1,1)",
                2 => "Float) = 0",
                3 => "Range(0,1)) = 0",
                4 => "2D) = \"white\" {}",
                _ => throw new InvalidOperationException()
            }));
            return $$"""
                Shader "{{asset.Name}}" {
                    Properties { {{string.Join("\n",declarations)}} }
                    SubShader { Tags { "RenderType"="Opaque" }
                        CGPROGRAM
                        #pragma shader_feature_local_fragment _ USE_NORMAL_MAPS
                        #pragma shader_feature_local_fragment _ USE_MATCAP
                        ENDCG
                    }
                    Fallback "{{asset.FallbackName}}"
                }
                """;
        }
        File.WriteAllText(PathFor(diffuse.Guid),Fixture(diffuse));
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        var compiler = new ShaderLabCompiler(scene,"",PathFor,_=>throw new Exception(),(_,_)=>throw new Exception());
        var mat = Mapping(("m_ValidKeywords", Sequence(Text("USE_NORMAL_MAPS"),Text("USE_MATCAP"),Text("OTHER"))),
            ("m_SavedProperties",Mapping(("m_TexEnvs",Sequence()))));
        string source = Fixture(toon);
        File.WriteAllText(PathFor(toon.Guid),source.Replace("_Ramp ","_Other "));
        Assert.Throws<InvalidDataException>(()=>compiler.AndroidMaterial("toon",mat,toon.Guid,assets));
        File.WriteAllText(PathFor(toon.Guid),source);
        compiler.AndroidMaterial("toon",mat,toon.Guid,assets);
        Assert.Equal(79,root.Snapshots[toon.Key]["m_PropInfo"]["m_Props"].Children.Count);
        Assert.Equal(4,AndroidShader.Plan(root.Snapshots,[toon.Key]).Count);
        Assert.Equal(new[]{"USE_MATCAP","USE_NORMAL_MAPS"},root.Snapshots["AvatarMaterial.toon"]["m_ValidKeywords"]
            .Children.Select(k=>k.GetValue<string>()).OrderBy(k=>k));
    }

    [Fact]
    public void AndroidStandardLiteKeepsSavedPropertiesAndFeatures()
    {
        var folder = Directory.CreateDirectory(Path.Combine(assets, "Packages", "com.vrchat.base", "Runtime",
            "VRCSDK", "Sample Assets", "Shaders", "Mobile"));
        string FileFor(string guid) => Path.Combine(folder.FullName,
            $"VRChat-Mobile-{AndroidShader.ForMaterial(guid).File}.shader");
        var lite = AndroidShader.StandardLite;
        var diffuse = AndroidShader.MobileDiffuse;
        static string Declare(string names, string type, string value) =>
            string.Join("\n", names.Split(' ').Select(n => $"_{n} (\"Fixture\", {type}) = {value}"));
        File.WriteAllText(FileFor(diffuse.Guid), $$"""
            Shader "{{diffuse.Name}}" {
                Properties { _MainTex ("Test", 2D) = "white" {} }
                SubShader { Tags { "RenderType"="Opaque" } }
                Fallback "Diffuse"
            }
            """);
        string source = $$"""
            Shader "{{lite.Name}}" {
                Properties {
                    {{Declare("MainTex MetallicGlossMap BumpMap OcclusionMap EmissionMap DetailMask DetailAlbedoMap DetailNormalMap", "2D", "\"white\" {}")}}
                    {{Declare("Color EmissionColor", "Color", "(1,1,1,1)")}}
                    {{Declare("BumpScale UVSec DetailNormalMapScale SpecularHighlights GlossyReflections EnableGeometricSpecularAA LightmapType Bicubic", "Float", "0")}}
                    {{Declare("Metallic Glossiness OcclusionStrength SpecularAAScreenSpaceVariance SpecularAAThreshold", "Range(0,1)", "0")}}
                }
                SubShader {
                    Tags { "RenderType"="Opaque" }
                    CGPROGRAM
                    #pragma shader_feature_fragment _ _EMISSION
                    #pragma shader_feature _ _DETAIL
                    ENDCG
                }
                Fallback "{{diffuse.Name}}"
            }
            """;
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        var compiler = new ShaderLabCompiler(scene, "", FileFor, _ => throw new Exception(), (_, _) => throw new Exception());
        var mat = Mapping(("m_ValidKeywords", Sequence(Text("_EMISSION"), Text("_DETAIL"), Text("UNRELATED"))),
            ("m_SavedProperties", Mapping(("m_Floats", Sequence(Mapping(("_Glossiness", Text("0.37"))))),
                ("m_Colors", Sequence(Mapping(("_EmissionColor", Mapping(("r", Text("0.5")), ("g", Text("0")),
                    ("b", Text("1")), ("a", Text("1"))))))))));
        File.WriteAllText(FileFor(lite.Guid), source.Replace("_Glossiness", "_Other"));
        Assert.Throws<InvalidDataException>(() => compiler.AndroidMaterial("paint", mat, lite.Guid, assets));
        File.WriteAllText(FileFor(lite.Guid), source);
        compiler.AndroidMaterial("paint", mat, lite.Guid, assets);
        Assert.Equal(33, root.Snapshots[lite.Key]["m_KeywordNames"].Children.Count);
        Assert.Equal(23, root.Snapshots[lite.Key]["m_PropInfo"]["m_Props"].Children.Count);
        var data = root.Snapshots["AvatarMaterial.paint"];
        Assert.Equal(0.37f, data["m_Floats"].Children.Single()["second"].GetValue<float>());
        Assert.Equal(0.5f, data["m_Colors"].Children.Single()["second"]["r"].GetValue<float>());
        Assert.Equal(new[] { "_DETAIL", "_EMISSION" },
            data["m_ValidKeywords"].Children.Select(k => k.GetValue<string>()));
    }

    [Theory]
    [InlineData("affc81f3d164d734d8f13053effb1c5c", "ToonLit", "Toon Lit", null)]
    [InlineData("3ad043b7f9839cb48a75a9238d433dec", "MatCapLit", "MatCap Lit", "_MatCap")]
    [InlineData("f8c1f8ac363df824899534a0b30eef00", "BumpedDiffuse", "Bumped Diffuse", "_BumpMap")]
    public void AndroidMaterialsShareStrippedFallbacks(string guid, string file, string name, string slot)
    {
        var folder = Directory.CreateDirectory(Path.Combine(assets, "Packages", "com.vrchat.base", "Runtime",
            "VRCSDK", "Sample Assets", "Shaders", "Mobile"));
        var paths = new Dictionary<string, string>();
        void Declare(string key, string filename, string label, string fallback, string extra)
        {
            string path = Path.Combine(folder.FullName, $"VRChat-Mobile-{filename}.shader");
            paths[key] = path;
            File.WriteAllText(path, $$"""
                Shader "VRChat/Mobile/{{label}}" {
                    Properties {
                        _MainTex ("Example", 2D) = "white" {}
                        {{extra}}
                    }
                    SubShader { Tags { "RenderType"="Opaque" "Queue"="Geometry" } }
                    FallBack "{{fallback}}"
                }
                """);
        }
        var diffuse = AndroidShader.MobileDiffuse;
        Declare(diffuse.Guid, "Diffuse", "Diffuse", "Diffuse", "");
        Declare(guid, file, name, diffuse.Name, slot == null ? "" : slot + " (\"Other\", 2D) = \"white\" {}");
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        var compiler = new ShaderLabCompiler(scene, "", key => paths[key], _ => throw new Exception(),
            (_, _) => throw new Exception("Android must not run the desktop compiler"));
        var mat = Mapping(("m_SavedProperties", Mapping(("m_TexEnvs", Sequence()))));
        string original = File.ReadAllText(paths[guid]);
        foreach (var altered in new[] { original.Replace("_MainTex", "_Other"), original.Replace("2D", "Cube"),
            original.Replace(diffuse.Name, "Unexpected") })
        {
            File.WriteAllText(paths[guid], altered);
            Assert.Throws<InvalidDataException>(() => compiler.AndroidMaterial("paint", mat, guid, assets));
        }
        File.WriteAllText(paths[guid], original);
        compiler.AndroidMaterial("paint", mat, guid, assets);
        compiler.AndroidMaterial("other", mat, diffuse.Guid, assets);
        compiler.AndroidMaterial("copy", mat, guid, assets);
        string Shader(string id) => root.Snapshots["AvatarMaterial." + id]["shader"].GetValue<string>();
        Assert.Equal(Shader("paint"), Shader("copy"));
        var plan = AndroidShader.Plan(root.Snapshots, [Shader("paint"), Shader("other")]);
        Assert.Equal(4, plan.Count);
        Assert.Equal(6, plan.Values.Sum(s => s.Dependencies().Count()));
        foreach (var key in plan.Keys) Assert.Empty(root.Snapshots[key]["passes"].Children);
        var direct = root.Snapshots[Shader("paint")];
        Assert.Equal(slot == null ? 1 : 2, direct["m_PropInfo"]["m_Props"].Children.Count);
        Assert.Equal(25, direct["m_KeywordNames"].Children.Count);
        Assert.Equal(diffuse.Name, direct["m_FallbackName"].Value);
        var incomplete = root.Snapshots.ToDictionary(pair => pair.Key, pair => pair.Value);
        incomplete.Remove(diffuse.Key);
        Assert.Throws<InvalidDataException>(() => AndroidShader.Plan(incomplete, [direct.Key]));
    }

    [Fact]
    public void AndroidRejectsDesktopAndUnrecognizedShaderIdentities()
    {
        Assert.Throws<NotSupportedException>(() => AndroidShader.ForMaterial("0000000000000000f000000000000000"));
        Assert.Throws<NotSupportedException>(() => AndroidShader.Plan(new Dictionary<string, ObjectSnapshot>(), ["AvatarShader.0"]));
        var scene = new SceneDocument();
        scene.CreateGameObject("Avatar");
        var shader = Path.Combine(assets, "custom.shader");
        File.WriteAllText(shader, "Shader \"VRChat/Mobile/Diffuse\" {}");
        var compiler = new ShaderLabCompiler(scene, "", _ => shader, _ => throw new Exception(), (_, _) => throw new Exception());
        Assert.Throws<InvalidDataException>(() => compiler.AndroidMaterial("paint", Mapping(), AndroidShader.MobileDiffuse.Guid, assets));
    }
}
