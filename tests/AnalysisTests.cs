// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Unilacrum.Analysis;
using Xunit;

public sealed class AnalysisTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(root, true);

    void Write(string name, string content)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    const string Sample = """
        using System;
        using System.Collections.Generic;
        using UnityEngine;
        using UnityEngine.Serialization;
        namespace Demo {
            public enum Mode { A, B = 42 }
            [Serializable] public struct Options { public int count; }
            [Serializable] public class Settings { public Mode mode; public Options options; }
            public interface IEffect {}
            public abstract class Parent : MonoBehaviour {
                [SerializeField] private float inherited;
                [NonSerialized] public string skip;
            }
            public class Lamp : Parent {
                [SerializeField, FormerlySerializedAs("intensity"), FormerlySerializedAs("brightness")] private float power;
                [SerializeReference] private List<IEffect> effects;
                public Settings settings;
                public Transform[] targets;
                public Vector3 offset;
                [field: SerializeField] public int Level { get; set; }
                public static int global;
                public const int Constant = 1;
                public readonly int readOnly;
                public decimal money;
                public string Title { get; set; }
                public int[,] multi;
                public List<int[]> nested;
                public Dictionary<string,int> map;
                public IEffect effect;
            }
        }
        """;

    // Test-only, independently authored declarations. No Unity binaries or project builds.
    const string Contracts = """
        using System;
        namespace UnityEngine {
            public class Object {}
            public class MonoBehaviour : Object {}
            public class Transform : Object {}
            public struct Vector3 {}
            public class SerializeField : Attribute {}
            public class SerializeReference : Attribute {}
        }
        namespace UnityEngine.Serialization {
            [AttributeUsage(AttributeTargets.Field, AllowMultiple=true)]
            public class FormerlySerializedAsAttribute : Attribute {
                public FormerlySerializedAsAttribute(string value) {}
            }
        }
        """;

    static byte[] Compile(string assembly, string text, params MetadataReference[] references)
    {
        var compilation = CSharpCompilation.Create(assembly, [CSharpSyntaxTree.ParseText(text)],
            references.Prepend(MetadataReference.CreateFromFile(typeof(object).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var result = compilation.Emit(output);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return output.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceAndPluginHaveSameSchema(bool plugin)
    {
        const string dll = "Assets/Demo.dll";
        string path = plugin ? dll : "Assets/Lamp.cs";
        Write(path + ".meta", "guid: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n");
        if (plugin)
        {
            var marker = Path.Combine(root, "executed");
            var initializer = "class Startup { [System.Runtime.CompilerServices.ModuleInitializer] " +
                "internal static void Init() => System.IO.File.WriteAllText(@\"" + marker + "\", \"ran\"); }";
            var api = MetadataReference.CreateFromImage(Compile("TestEngineContract", Contracts));
            File.WriteAllBytes(Path.Combine(root, dll), Compile("Demo", Sample + initializer, api));
            Assert.Empty(MonoBehaviourAnalyzer.AnalyzeProject(root).Components);
        }
        else Write(path, Sample);

        var result = MonoBehaviourAnalyzer.AnalyzeProject(root, new() { ExternalDlls = plugin ? [dll] : [] });
        Assert.False(File.Exists(Path.Combine(root, "executed")));
        var c = Assert.Single(result.Components);
        Assert.Equal("Demo.Lamp", c.Name);
        Assert.Equal(new string('a', 32), c.Guid);
        Assert.Equal(plugin ? Origin.Metadata : Origin.Source, c.Origin);
        Assert.Equal(new[] { "inherited", "power", "effects", "settings", "targets", "offset", "<Level>k__BackingField" },
            c.Fields.Select(f => f.Name));
        Assert.Equal(new[] { "intensity", "brightness" }, c.Fields[1].FormerNames);
        Assert.Equal(Shape.List, c.Fields[2].Shape);
        Assert.Equal(FieldKind.ManagedReference, c.Fields[2].Kind);
        Assert.Equal(Shape.Array, c.Fields[4].Shape);
        Assert.Equal(FieldKind.ObjectReference, c.Fields[4].Kind);
        Assert.Equal(FieldKind.EngineValue, c.Fields[5].Kind);
        Assert.Equal(3, result.DataTypes.Length);
        Assert.Equal("42", result.DataTypes.Single(t => t.Name == "Demo.Mode").EnumValues["B"]);
    }

    [Fact]
    public void KeepsDistinctConstructedTypesAndDiagnosesMissingFields()
    {
        Write("Assets/Test.cs", """
            [System.Serializable] public class Box<T> { public T value; }
            public class Test : UnityEngine.MonoBehaviour {
                public Box<int> number;
                public Box<string> text;
                public MissingPlugin unknown;
            }
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        Assert.Equal(new[] { "int", "string" }, result.DataTypes.Select(t => Assert.Single(t.Fields).Type));
        Assert.Equal(FieldKind.Unknown, Assert.Single(result.Components).Fields.Last().Kind);
        Assert.Contains(result.Issues, issue => issue.Code == "UnknownFieldType");
    }

    [Fact]
    public void MismatchedSourceFileRespectsExplicitTypeEvidence()
    {
        const string guid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        Write("Assets/Other.cs.meta", "guid: " + guid);
        Write("Assets/Other.cs", "namespace Demo { class Lamp : UnityEngine.MonoBehaviour {} }");
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        var hint = new ScriptBinding(guid, 11500000, "Assembly-CSharp", "Demo.Lamp");
        var wrong = hint with { Name = "Demo.Other" };
        Assert.Equal(MatchStatus.UniqueSourceCandidate, new ScriptIndex(result).Resolve(guid, 11500000).Status);
        Assert.Equal(MatchStatus.ClassIdentifier, new ScriptIndex(result, [], [hint]).Resolve(guid, 11500000).Status);
        Assert.Equal(MatchStatus.NeedsBinding, new ScriptIndex(result, [], [wrong]).Resolve(guid, 11500000).Status);
        Assert.Equal(MatchStatus.NeedsBinding, new ScriptIndex(result, [], [hint with { FileId = 2 }]).Resolve(guid, 2).Status);
        Assert.Equal(MatchStatus.Ambiguous, new ScriptIndex(result, [], [hint, wrong]).Resolve(guid, 11500000).Status);
        Assert.Equal(MatchStatus.Binding, new ScriptIndex(result, [hint, hint], [wrong]).Resolve(guid, 11500000).Status);
        Assert.Equal(MatchStatus.Ambiguous, new ScriptIndex(result, [hint, wrong]).Resolve(guid, 11500000).Status);
    }

    [Theory]
    [InlineData("class Other {}", MatchStatus.NeedsBinding)]
    [InlineData("class Helper {}", MatchStatus.NeedsBinding)]
    [InlineData("class Second : Parent {}", MatchStatus.Ambiguous)]
    [InlineData("class Other : Parent {}", MatchStatus.SourceFile)]
    [InlineData("class Data : UnityEngine.ScriptableObject {}", MatchStatus.NeedsBinding)]
    [InlineData("", MatchStatus.UniqueSourceCandidate)]
    public void CountsAllTopLevelDeclarationsBeforeSelectingAComponent(string extra, MatchStatus expected)
    {
        const string guid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        Write("Assets/Parent.cs", "public abstract class Parent : UnityEngine.MonoBehaviour {}");
        Write("Assets/Other.cs.meta", "guid: " + guid);
        Write("Assets/Other.cs", "namespace Demo { " + extra +
            " internal class Lamp : Parent { public enum Mode { On, Off } } }");
        var match = new ScriptIndex(MonoBehaviourAnalyzer.AnalyzeProject(root)).Resolve(guid, 11500000);
        Assert.Equal(expected, match.Status);
        if (expected == MatchStatus.UniqueSourceCandidate) Assert.Equal("Demo.Lamp", match.Component!.Name);
        if (expected == MatchStatus.SourceFile) Assert.Equal("Demo.Other", match.Component!.Name);
    }

    [Theory]
    [InlineData("partial class Lamp : UnityEngine.MonoBehaviour {}")]
    [InlineData("class Outer { public class Lamp : UnityEngine.MonoBehaviour {} }")]
    [InlineData("namespace A { class Lamp : UnityEngine.MonoBehaviour {} } namespace B {}")]
    [InlineData("namespace A { class Lamp : UnityEngine.MonoBehaviour {} }\n#if NEVER\nnamespace B {}\n#endif")]
    public void SkipsUnsafeSourceFallbacks(string source)
    {
        const string guid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        Write("Assets/Other.cs.meta", "guid: " + guid);
        Write("Assets/Other.cs", source);
        var match = new ScriptIndex(MonoBehaviourAnalyzer.AnalyzeProject(root)).Resolve(guid, 11500000);
        Assert.Equal(MatchStatus.NeedsBinding, match.Status);
    }

    [Fact]
    public void AvoidsGuessingAmbiguousOrUnmappedScripts()
    {
        const string guid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        Write("Assets/Test.cs.meta", "guid: " + guid);
        Write("Assets/Test.cs", """
            namespace A { class Test : UnityEngine.MonoBehaviour {} }
            namespace B { class Test : UnityEngine.MonoBehaviour {} }
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        var index = new ScriptIndex(result);
        Assert.Equal(MatchStatus.Ambiguous, index.Resolve(guid, 11500000).Status);
        Assert.Equal(MatchStatus.NeedsBinding, index.Resolve(guid, 123).Status);
        var mapped = new ScriptIndex(result, [new(guid, 123, "Assembly-CSharp", "B.Test")]);
        Assert.Equal("B.Test", mapped.Resolve(guid, 123).Component.Name);
    }

    [Fact]
    public void HandlesAsmdefsPartialClassesAndDefines()
    {
        Write("Packages/demo/Core.asmdef", """{"name":"Core","autoReferenced":false}""");
        Write("Packages/demo/Core.asmdef.meta", "guid: bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        Write("Packages/demo/Base.cs", "public abstract class Base : UnityEngine.MonoBehaviour { public int x; }");
        Write("Assets/A/View.asmdef", """
            {"name":"View","references":["GUID:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"],"defineConstraints":["TEST || OTHER","!DISABLED"],"includePlatforms":["Editor"]}
            """);
        Write("Assets/A/View.cs", """
            using A = UnityEngine.SerializeField;
            public partial class View : Base {
                #if TEST
                [A] private int y;
                #endif
            }
            """);
        Write("Assets/Extra/More.asmref", """{"reference":"View"}""");
        Write("Assets/Extra/Z.cs", "public partial class View { public string z; }");
        Write("Assets/Other.cs", "class MonoBehaviour {} class Impostor : MonoBehaviour { public int nope; }");
        Assert.Empty(MonoBehaviourAnalyzer.AnalyzeProject(root).Components);
        Assert.Empty(MonoBehaviourAnalyzer.AnalyzeProject(root, new() { Defines = ["TEST", "DISABLED"] }).Components);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root, new() { Defines = ["TEST"] });
        var view = Assert.Single(result.Components);
        Assert.Equal("View", view.Assembly);
        Assert.Equal(new[] { "x", "y", "z" }, view.Fields.Select(f => f.Name));
        Assert.Empty(MonoBehaviourAnalyzer.AnalyzeProject(root, new() { Platform = "Android", Defines = ["TEST"] }).Components);
    }

    [Theory]
    [InlineData("Assets/UnityEngine.CoreModule.dll")]
    [InlineData("Assets/UnityEditor.dll")]
    [InlineData("Library/Plugins/Example.dll")]
    [InlineData("Assets/Example.assetbundle")]
    public void RejectsNonPluginInputsBeforeParsing(string path)
    {
        Write("Assets/Empty.cs", "");
        Write(path, "not a PE");
        Assert.Throws<InvalidDataException>(() => MonoBehaviourAnalyzer.AnalyzeProject(root, new() { ExternalDlls = [path] }));
    }

    void Plugin(string path, byte[] bytes)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, bytes);
    }

    [Fact]
    public void ResolvesOnlyReachableDependenciesInSelectedDirectories()
    {
        var api = MetadataReference.CreateFromImage(Compile("TestEngineContract", Contracts));
        var leaf = Compile("Leaf", "[System.Serializable] public struct Tuning { public float scale; }");
        var middle = Compile("Middle", """
            public abstract class Parent : UnityEngine.MonoBehaviour { public Tuning options; }
            """, api, MetadataReference.CreateFromImage(leaf));
        var main = Compile("Main", "public sealed class Lamp : Parent { public int power; }",
            api, MetadataReference.CreateFromImage(middle));
        Plugin("Assets/Main.dll", main);
        Plugin("Assets/Plugins/Middle.dll", middle);
        Plugin("Assets/Plugins/Leaf.dll", leaf);
        Write("Assets/Plugins/Unused.dll", "not managed");
        Write("Assets/Plugins/UnityEngine.CoreModule.dll", "excluded");
        var options = new AnalysisOptions { ExternalDlls = ["Assets/Main.dll"] };
        var isolated = MonoBehaviourAnalyzer.AnalyzeProject(root, options);
        Assert.Single(isolated.Plugins);
        Assert.Empty(isolated.Components);
        Assert.Contains(isolated.Issues, i => i.Code == "MissingPluginDependency" && i.Location == "Main/Middle");

        var result = MonoBehaviourAnalyzer.AnalyzeProject(root, options with { DllSearchDirectories = ["Assets/Plugins"] });
        Assert.Equal(3, result.Plugins.Length);
        Assert.Equal(2, result.Plugins.Count(p => p.Source == PluginSource.Dependency));
        Assert.Equal(new[] { "options", "power" }, Assert.Single(result.Components).Fields.Select(f => f.Name));
        Assert.Equal("Tuning", Assert.Single(result.DataTypes).Name);
        Assert.DoesNotContain(result.Issues, i => i.Code == "InvalidPluginMetadata");
        Plugin("Assets/Second/Middle.dll", middle);
        var duplicate = MonoBehaviourAnalyzer.AnalyzeProject(root, options with
            { DllSearchDirectories = ["Assets/Plugins", "Assets/Second"] });
        Assert.Single(duplicate.Plugins);
        Assert.Contains(duplicate.Issues, i => i.Code == "AmbiguousPluginDependency");
        Plugin("Assets/Second/Middle.dll", leaf);
        var mismatch = MonoBehaviourAnalyzer.AnalyzeProject(root, options with { DllSearchDirectories = ["Assets/Second"] });
        Assert.Single(mismatch.Plugins);
        Assert.Contains(mismatch.Issues, i => i.Code == "PluginIdentityMismatch");
    }

    [Fact]
    public void SdkOptInResolvesNestedMetadataOnlyInRegisteredPackageAndAllowedAsmdef()
    {
        const string folder = "Packages/local-sdk/Runtime/VRCSDK/Plugins/";
        Write("Packages/local-sdk/package.json", """{"name":"com.vrchat.avatars","version":"3.10.6"}""");
        var plugin = Compile("VRCSDK3A", """
            namespace Example {
                public class Menu {
                    [System.Serializable] public class Control { public string label; }
                }
            }
            """);
        Plugin(folder + "VRCSDK3A.dll", plugin);
        Write(folder + "Other.dll", "unrelated");
        Write(folder + "VRCSDK3A-Editor.dll", "not a runtime plugin");
        Write("Packages/Other/Runtime/VRCSDK/Plugins/VRCSDKBase.dll", "wrong package");
        Write("Assets/With/With.asmdef", """
            {"name":"With","overrideReferences":true,"precompiledReferences":["VRCSDK3A.dll"]}
            """);
        Write("Assets/Without/Without.asmdef", """{"name":"Without","overrideReferences":true}""");
        foreach (var name in new[] { "With", "Without" })
            Write("Assets/" + name + "/Widget.cs", """
                #nullable enable
                public class Widget : UnityEngine.MonoBehaviour { public Example.Menu.Control? data; }
                """);
        Assert.Empty(MonoBehaviourAnalyzer.AnalyzeProject(root).Plugins);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root, new() { IncludeVrchatSdk = true });
        Assert.Equal(PluginSource.VrchatSdk, Assert.Single(result.Plugins).Source);
        Assert.DoesNotContain(result.Issues, i => i.Code == "InvalidPluginMetadata");
        Assert.Equal(FieldKind.Class, result.Components.Single(t => t.Assembly == "With").Fields.Single().Kind);
        Assert.Equal(FieldKind.Unknown, result.Components.Single(t => t.Assembly == "Without").Fields.Single().Kind);
        Assert.Equal("label", Assert.Single(Assert.Single(result.DataTypes).Fields).Name);
    }

    [Fact]
    public void ResolvesEngineEnumsAndNullableInlineClassesInNestedFields()
    {
        Write("Assets/Lamp.cs", """
            #nullable enable
            using UnityEngine;
            using UnityEngine.Rendering;
            public class Lamp : MonoBehaviour { public HumanBodyBones bone; public Options options; }
            [System.Serializable] public struct Options {
                public TextureFormat format;
                public ShaderPropertyType property;
                public AnimationCurve? curve;
                public Gradient? gradient;
                public RectOffset? padding;
                public Vector3? unsupported;
            }
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        Assert.Equal(FieldKind.Enum, Assert.Single(result.Components).Fields.Single(f => f.Name == "bone").Kind);
        var options = result.DataTypes.Single(t => t.Name == "Options");
        Assert.Equal(new[] { FieldKind.Enum, FieldKind.Enum, FieldKind.EngineValue,
            FieldKind.EngineValue, FieldKind.EngineValue }, options.Fields.Select(f => f.Kind));
        Assert.DoesNotContain(result.Issues, i => i.Code == "UnknownFieldType");
    }

    [Fact]
    public void ResolvesMaskReferenceInPluginWithoutLoadingEngineModule()
    {
        var api = MetadataReference.CreateFromImage(Compile("TestEngineContract",
            Contracts + "namespace UnityEngine { public class AvatarMask : Object {} }"));
        Plugin("Assets/LayerPlugin.dll", Compile("LayerPlugin", """
            public class Player : UnityEngine.MonoBehaviour { public Layer[] layers; }
            [System.Serializable] public struct Layer { public UnityEngine.AvatarMask mask; }
            """, api));
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root, new() { ExternalDlls = ["Assets/LayerPlugin.dll"] });
        Assert.Equal(FieldKind.ObjectReference, Assert.Single(Assert.Single(result.DataTypes).Fields).Kind);
    }

    [Fact]
    public void PluginCanReferenceEmbeddedSourceAssembly()
    {
        const string parent = "public abstract class Base : UnityEngine.MonoBehaviour { public int inherited; }";
        var api = MetadataReference.CreateFromImage(Compile("TestEngineContract", Contracts));
        var shared = MetadataReference.CreateFromImage(Compile("Shared", parent, api));
        Plugin("Assets/Main.dll", Compile("Main", "public class Widget : Base {}", shared, api));
        Write("Packages/shared/Shared.asmdef", """{"name":"Shared"}""");
        Write("Packages/shared/Shared.cs", parent);
        var analysis = MonoBehaviourAnalyzer.AnalyzeProject(root, new() { ExternalDlls = ["Assets/Main.dll"] });
        Assert.DoesNotContain(analysis.Issues, i => i.Code == "MissingPluginDependency" && i.Location == "Main/Shared");
        Assert.Equal("inherited", Assert.Single(Assert.Single(analysis.Components).Fields).Name);
    }

    [Fact]
    public void IdentifierMustAgreeWithPluginGuidAndBeUnambiguous()
    {
        const string guid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var api = MetadataReference.CreateFromImage(Compile("TestEngineContract", Contracts));
        Plugin("Assets/Pair.dll", Compile("Pair", """
            namespace Demo {
                public class First : UnityEngine.MonoBehaviour {}
                public class Second : UnityEngine.MonoBehaviour {}
            }
            """, api));
        Write("Assets/Pair.dll.meta", "guid: " + guid);
        var analysis = MonoBehaviourAnalyzer.AnalyzeProject(root, new() { ExternalDlls = ["Assets/Pair.dll"] });
        var first = new ScriptBinding(guid, -21, "Pair", "Demo.First");
        var other = first with { Name = "Demo.Second" };
        var index = new ScriptIndex(analysis, [], [first, first with { Guid = guid.ToUpperInvariant() }]);
        Assert.Equal(MatchStatus.ClassIdentifier, index.Resolve(guid, -21).Status);
        Assert.Equal("Demo.First", index.Resolve(guid, -21).Component.Name);
        Assert.Equal(MatchStatus.NeedsBinding, index.Resolve(guid, -22).Status);
        Assert.Equal(MatchStatus.NoType, index.Resolve(new string('b', 32), -21).Status);
        Assert.Equal(MatchStatus.Ambiguous, new ScriptIndex(analysis, [], [first, other]).Resolve(guid, -21).Status);
        Assert.Equal(MatchStatus.NeedsBinding,
            new ScriptIndex(analysis, [], [first with { Assembly = "Wrong" }]).Resolve(guid, -21).Status);
        Assert.Equal("Demo.Second", new ScriptIndex(analysis, [other], [first]).Resolve(guid, -21).Component.Name);
    }
}
