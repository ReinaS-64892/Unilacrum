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
}
