using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Unilacrum.Analysis;

public static class MonoBehaviourAnalyzer
{
    private static readonly CSharpCompilationOptions Options = new(OutputKind.DynamicallyLinkedLibrary,
        allowUnsafe: true, metadataImportOptions: MetadataImportOptions.All);
    private static readonly Lazy<MetadataReference[]> Framework = new(() =>
        new[] { "System.Private.CoreLib", "System.Runtime", "netstandard", "mscorlib", "System.Collections",
                "System.Linq", "System.Runtime.InteropServices", "System.ComponentModel.Primitives" }
            .Select(name => MetadataReference.CreateFromFile(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),
                name + ".dll"))).ToArray());

    // Name-only contracts for semantic binding. These are never emitted or loaded.
    internal static readonly string[] Values = ["Vector2", "Vector3", "Vector4", "Vector2Int", "Vector3Int",
        "Color", "Color32", "Rect", "RectInt", "Bounds", "BoundsInt", "LayerMask", "AnimationCurve", "Gradient",
        "Quaternion", "Matrix4x4", "RectOffset", "Keyframe", "Hash128"];
    private static readonly string[] Assets = ["GameObject", "Material", "Texture", "Texture2D", "Sprite", "Mesh",
        "AudioClip", "AnimationClip", "Shader", "TextAsset", "RuntimeAnimatorController", "Font"];
    private static readonly string[] Components = ["Animator", "Camera", "Light", "Renderer", "MeshRenderer",
        "SkinnedMeshRenderer", "MeshFilter", "Collider", "Rigidbody", "AudioSource", "ParticleSystem"];
    internal static readonly HashSet<string> ObjectTypes = [.. Assets, .. Components, "Object", "Transform",
        "RectTransform", "MonoBehaviour", "Behaviour", "Component", "ScriptableObject"];

    private static readonly Lazy<MetadataReference> Contracts = new(() =>
    {
        var text = """
            namespace UnityEngine {
                public class Object {}
                public class Component : Object {}
                public class Behaviour : Component {}
                public class MonoBehaviour : Behaviour {}
                public class ScriptableObject : Object {}
                public class Transform : Component {}
                public class RectTransform : Transform {}
                public class SerializeField : System.Attribute {}
                public class SerializeReference : System.Attribute {}
                public class HideInInspector : System.Attribute {}
            }
            namespace UnityEngine.Serialization {
                [System.AttributeUsage(System.AttributeTargets.Field, AllowMultiple=true)]
                public class FormerlySerializedAsAttribute : System.Attribute {
                    public FormerlySerializedAsAttribute(string oldName) {}
                }
            }
            """;
        text += "namespace UnityEngine {";
        foreach (var name in Values) text += $"public struct {name} {{}}";
        foreach (var name in Assets) text += $"public class {name} : Object {{}}";
        foreach (var name in Components) text += $"public class {name} : Component {{}}";
        return CSharpCompilation.Create("UnityEngine.CoreModule", [CSharpSyntaxTree.ParseText(text + "}")],
            Framework.Value, Options).ToMetadataReference();
    });

    public static AnalysisResult AnalyzeProject(string root, AnalysisOptions? options = null)
    {
        options ??= new();
        var project = new ProjectFiles(root, options);
        var plugins = new Dictionary<string, ExternalAssembly>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var path in options.ExternalDlls.Select(project.Plugin).Distinct())
            {
                var plugin = new ExternalAssembly(project.Root, path);
                if (project.Groups.ContainsKey(plugin.Name) || !plugins.TryAdd(plugin.Name, plugin))
                {
                    plugin.Dispose();
                    throw new InvalidDataException("Duplicate external assembly name.");
                }
            }
            return Analyze(project, plugins);
        }
        finally
        {
            foreach (var plugin in plugins.Values) plugin.Dispose();
        }
    }

    private static AnalysisResult Analyze(ProjectFiles project, Dictionary<string, ExternalAssembly> plugins)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: project.Defines);
        var built = new Dictionary<string, CSharpCompilation>();
        var building = new HashSet<string>();
        CSharpCompilation Compile(SourceGroup group)
        {
            if (built.TryGetValue(group.Name, out var ready)) return ready;
            if (!building.Add(group.Name)) throw new InvalidDataException("Cyclic assembly references.");
            var references = new List<MetadataReference>(Framework.Value);
            if (!group.NoEngineReferences) references.Add(Contracts.Value);
            foreach (var dll in plugins.Values)
                if (!group.OverrideReferences || group.Plugins.Contains(Path.GetFileName(dll.Path)))
                    references.Add(dll.Reference);

            var dependencies = group.Name switch
            {
                "Assembly-CSharp" or "Assembly-CSharp-Editor" => project.Groups.Values
                    .Where(g => g.Enabled && g.AutoReferenced && g.Name != "Assembly-CSharp-Editor" && g.Name != group.Name)
                    .Select(g => g.Name),
                _ => group.References.Select(project.Resolve)
            };
            foreach (var name in dependencies.Distinct())
            {
                if (project.Groups.TryGetValue(name, out var target) && target.Enabled)
                    references.Add(Compile(target).ToMetadataReference());
                else project.Issues.Add(new("MissingAssemblyReference", group.Name));
            }
            var localParse = parse.WithPreprocessorSymbols(project.Defines.Concat(group.VersionDefines).Distinct());
            var trees = group.Files.Select(f => CSharpSyntaxTree.ParseText(project.Read(f), localParse, path: f));
            var compilation = CSharpCompilation.Create(group.Name, trees, references, Options);
            built.Add(group.Name, compilation);
            building.Remove(group.Name);
            return compilation;
        }

        var extractor = new SchemaExtractor(project, plugins);
        foreach (var group in project.Groups.Values.Where(g => g.Enabled && g.Files.Count > 0))
        {
            var compilation = Compile(group);
            foreach (var errors in compilation.GetDeclarationDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
                         .GroupBy(d => d.Id))
                project.Issues.Add(new(errors.Key, group.Name, errors.Count()));
            extractor.Visit(compilation.Assembly);
        }
        var reader = CSharpCompilation.Create("Unilacrum.MetadataReader",
            references: Framework.Value.Append(Contracts.Value).Concat(plugins.Values.Select(p => p.Reference)),
            options: Options);
        foreach (var plugin in plugins.Values)
        {
            if (reader.GetAssemblyOrModuleSymbol(plugin.Reference) is IAssemblySymbol symbol) extractor.Visit(symbol);
            else project.Issues.Add(new("UnreadableAssembly", plugin.Path));
        }
        return extractor.Finish() with { Environment = project.Environment };
    }
}
