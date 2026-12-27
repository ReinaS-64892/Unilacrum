// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.IO.Compression;
using Unilacrum;
using Unilacrum.Analysis;
using Unilacrum.Behaviours;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;
using Xunit;

public sealed class BehaviourTests : IDisposable
{
    const string Guid = "0123456789abcdef0123456789abcdef";
    readonly string root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(root, true);

    private ScriptIndex Analyze()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        File.WriteAllText(Path.Combine(folder, "Lamp.cs.meta"), "guid: " + Guid);
        File.WriteAllText(Path.Combine(folder, "Lamp.cs"), """
            using UnityEngine;
            using UnityEngine.Serialization;
            using System.Collections.Generic;
            namespace Example {
                public abstract class Base : MonoBehaviour { [SerializeField] private bool active; }
                public class Lamp : Base {
                    public enum Mode { Dim, Bright = 42 }
                    public Mode selected;
                    [System.Serializable] public struct Item { public Mode mode; public float gain; }
                    [FormerlySerializedAs("oldCount")] public int count;
                    public List<Item> items;
                    public Transform target;
                    [SerializeReference] public object payload;
                    public string label;
                    public byte[] bytes;
                    public int missing;
                }
                public class Unused : MonoBehaviour { public string secret; }
            }
            """);
        return new ScriptIndex(MonoBehaviourAnalyzer.AnalyzeProject(root));
    }

    private static SceneDocument Copy(SceneDocument scene)
    {
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            var version = new byte[4];
            manifest.ReadExactly(version);
            Assert.Equal(new byte[] { 8, 1, 16, 6 }, version);
        }
        stream.Position = 0;
        return ScenePackage.Read(stream);
    }

    [Theory]
    [InlineData("Test.prefab")]
    [InlineData("Test.unity")]
    public void TypedEditsReachYamlAndPreserveUnmatchedData(string path)
    {
        var original = new SceneDocument();
        var node = original.AddNode("unity:1:2", "Root");
        node.AddComponent(114, 3, "MonoBehaviour", ("m_Script", Reference(11500000, Guid)),
            ("active", Text("1")), ("oldCount", Text("007")), ("target", Reference(2)),
            ("items", Sequence(Mapping(("mode", Text("42")), ("gain", Text("0.5"))))),
            ("payload", Mapping(("rid", Text("10")))),
            ("references", Mapping(("version", Text("2")), ("RefIds", Sequence(Mapping(
                ("rid", Text("10")), ("data", Mapping(("custom", Text("kept"))))))))),
            ("label", Text("00123")), ("bytes", Text("000aff")), ("m_Future", Text("future")));
        node.AddComponent(114, 4, "MonoBehaviour", ("m_Script", Reference(11500000, Guid)));
        node.AddComponent(114, 5, "MonoBehaviour", ("m_Script", Reference(11500000, new string('b', 32))),
            ("extra", Text("untouched")));
        var scene = SceneYaml.Import(SceneYaml.Export(original, path)[0].Content).Document;
        Assert.All(scene.MonoBehaviours, m => Assert.False(m.Resolved));
        var index = Analyze();
        Assert.Equal(1, index.Bind(scene));
        Assert.Equal(0, index.Bind(scene));
        var restored = Copy(scene);
        Assert.Equal(2, Assert.Single(restored.BehaviourSchemas).DataTypes.Count);
        var script = restored.MonoBehaviours.First();
        Assert.Equal("Example.Lamp", script.TypeName);
        Assert.Equal("Example.Base", script["active"].Member.DeclaringType);
        Assert.True((bool)script["active"].Value.Scalar);
        Assert.Equal(BehaviourFieldStatus.FormerName, script["count"].Status);
        Assert.Equal(7, script["count"].Value.Scalar);
        Assert.Equal("00123", script["label"].Value.Scalar);
        Assert.Equal(BehaviourFieldStatus.Missing, script["missing"].Status);
        Assert.Equal(BehaviourFieldStatus.UnknownField, script["m_Future"].Status);
        Assert.Equal(BehaviourFieldStatus.Matched, script["bytes"].Status);
        Assert.Equal(new byte[] { 0, 10, 255 }, Assert.IsType<byte[]>(script["bytes"].Value.PackedValues));
        script["bytes"].Value.PackedValues = new byte[] { 255, 1 };
        Assert.Equal(2, script["target"].Value.ObjectReference.FileId);
        Assert.Equal(10, script["payload"].Value.ManagedReferenceId);
        Assert.Equal("kept", script["payload"].Value.ManagedEntry["data"]["custom"].Scalar);
        var item = Assert.Single(script["items"].Value.Items);
        Assert.Equal("Bright", item.Fields.Single(f => f.Name == "mode").Value.EnumName);
        item.Fields.Single(f => f.Name == "gain").Value.Scalar = 1.25f;
        Assert.Throws<ArgumentException>(() => script["count"].Value.Scalar = "bad");
        script["count"].Value.Scalar = 12;
        script["active"].Value.Scalar = false;
        var final = SceneYaml.Import(SceneYaml.Export(Copy(restored), path)[0].Content).Document;
        var fields = final.Nodes[0].Components[0].Properties;
        Assert.Equal("ff01", fields["bytes"].Scalar);
        Assert.Equal("12", fields["oldCount"].Scalar);
        Assert.Empty(fields.Values("count"));
        Assert.Equal("0", fields["active"].Scalar);
        Assert.Equal("1.25", fields["items"][0]["gain"].Scalar);
        Assert.Equal("future", fields["m_Future"].Scalar);
        Assert.Equal("untouched", final.MonoBehaviours.Last().Component.Properties["extra"].Scalar);
    }

    [Fact]
    public void DiagnosesConflictsAndRechecksEditedScriptLinks()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("new", "Owner");
        node.AddComponent(114, 7, "MonoBehaviour", ("m_Script", Reference(11500000, Guid)),
            ("count", Text("1")), ("oldCount", Text("2")), ("items", Text("bad")),
            ("active", Text("2")), ("target", Mapping(("fileID", Text("bad")))));
        Analyze().Bind(scene);
        var script = Assert.Single(scene.MonoBehaviours);
        Assert.Equal(2, script.Fields.Count(f => f.Status == BehaviourFieldStatus.Ambiguous && f.Value == null));
        Assert.Equal(3, script.Fields.Count(f => f.Status == BehaviourFieldStatus.TypeMismatch));
        var schema = Assert.Single(scene.BehaviourSchemas);
        Assert.Throws<InvalidDataException>(() => scene.RegisterBehaviourSchema(schema));
        schema.FileId = 0;
        Assert.Throws<InvalidDataException>(() => scene.RegisterBehaviourSchema(schema));
        script.Component.ScriptReference["fileID"].Scalar = "555";
        Assert.False(Assert.Single(Copy(scene).MonoBehaviours).Resolved);
    }

    [Fact]
    public void ExternalSchemaSupportsVectorsAndLeavesBrokenValuesIntact()
    {
        var scene = new SceneDocument();
        scene.RegisterBehaviourSchema(new BehaviourSchema
        {
            Guid = Guid, FileId = -123,
            Component = new BehaviourType
            {
                Assembly = "Plugin", Name = "Plugin.Marker",
                Fields =
                {
                    new BehaviourMember { Name = "position", Type = "UnityEngine.Vector2", Kind = BehaviourKind.EngineValue },
                    new BehaviourMember { Name = "color", Type = "UnityEngine.Color", Kind = BehaviourKind.EngineValue }
                }
            }
        });
        scene.AddNode("root", "Root").AddComponent(114, 3, "MonoBehaviour", ("m_Script", Reference(-123, Guid)),
            ("position", Mapping(("x", Text("0")), ("y", Text("2.5")))),
            ("color", Mapping(("r", Text("zero")))));
        var view = Copy(scene).MonoBehaviours.Single();
        Assert.Equal(new System.Numerics.Vector2(0, 2.5f), view["position"].Value.NumericValue);
        Assert.Throws<ArgumentException>(() => view["position"].Value.NumericValue = System.Numerics.Vector3.One);
        Assert.Equal(BehaviourFieldStatus.TypeMismatch, view["color"].Status);
        Assert.Equal("zero", view["color"].Raw["r"].Scalar);
    }

    [Fact]
    public void NullableAnnotationsKeepStringsAndUnresolvedNestedTypes()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        File.WriteAllText(Path.Combine(folder, "Widget.cs.meta"), "guid: " + Guid);
        File.WriteAllText(Path.Combine(folder, "Widget.cs"), """
            #nullable enable
            [System.Serializable] public struct Info { public string? title; public string? note; }
            public class Widget : UnityEngine.MonoBehaviour {
                public Info info;
                public MissingSdk.Menu? menu;
                public int? unsupported;
            }
            """);
        var analysis = MonoBehaviourAnalyzer.AnalyzeProject(root);
        var scene = new SceneDocument();
        scene.AddNode("root", "Root").AddComponent(114, 5, "MonoBehaviour",
            ("m_Script", Reference(11500000, Guid)),
            ("info", Mapping(("title", Text("1.2.3")), ("note", Text("")))),
            ("menu", Mapping(("name", Text("Test")))));
        Assert.Equal(1, new ScriptIndex(analysis).Bind(scene));
        var script = Copy(scene).MonoBehaviours.Single();
        var fields = script["info"].Value.Fields.ToArray();
        Assert.Equal(2, fields.Length);
        Assert.All(fields, f => Assert.Equal(BehaviourFieldStatus.Matched, f.Status));
        Assert.Equal("", fields[1].Value.Scalar);
        fields[0].Value.Scalar = "new";
        Assert.Equal("new", fields[0].Raw.Scalar);
        Assert.Equal(BehaviourFieldStatus.UnknownType, script["menu"].Status);
        Assert.Equal("Test", script["menu"].Raw["name"].Scalar);
        Assert.DoesNotContain(script.Fields, f => f.Name == "unsupported");
    }

    [Fact]
    public void GeneratedComponentChecksPropertiesAtCompileTime()
    {
        var index = Analyze();
        var assembly = index.Resolve(Guid, 11500000).Component!.Assembly;
        var code = index.GenerateAssemblyExtensions(assembly)["Lamp"];
        Assert.Contains("items", code.UnsupportedFields);
        Assert.Contains("payload", code.UnsupportedFields);
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(code.Source)], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var usage = """
            using Unilacrum;
            using Unilacrum.Generated;
            public class Consumer {
                public static void Write(SceneNode node) {
                    var lamp = node.AddComponent<Lamp>();
                    lamp.count = 3;
                    lamp.target = node;
                    lamp.active = true;
                    lamp.selected = Lamp.Values_selected.Bright;
                    node.GetComponent<Lamp>()!.label = "Light";
                    lamp.count = null;
                    lamp.count = 4;
                }
                public static bool Check(SceneNode node) {
                    var lamp = node.GetComponent<Lamp>()!;
                    return lamp.count == 4 && lamp.active == true && lamp.target == node
                        && lamp.label == "Light" && lamp.selected == Lamp.Values_selected.Bright;
                }
            }
            """;
        var valid = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(usage));
        Assert.Empty(valid.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        using var output = new MemoryStream();
        Assert.True(valid.Emit(output).Success);
        var consumer = System.Reflection.Assembly.Load(output.ToArray()).GetType("Consumer")!;
        var write = consumer.GetMethod("Write")!.CreateDelegate<Action<SceneNode>>();
        var check = consumer.GetMethod("Check")!.CreateDelegate<Func<SceneNode, bool>>();
        var scene = new SceneDocument();
        write(scene.CreateGameObject("Root"));
        var prefab = SceneYaml.Export(scene, "Root.prefab").Single().Content!;
        Assert.True(check(SceneYaml.Import(prefab).Document.Roots.Single()));
        var invalid = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(usage.Replace("count = 3", "count = false")));
        Assert.Contains(invalid.GetDiagnostics(), d => d.Id == "CS0029");
    }
}
