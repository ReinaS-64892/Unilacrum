using System.Globalization;
using System.IO.Hashing;
using System.Numerics;
using System.Text;
using Assimp;
using Assimp.Configs;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

// Observed for fileIdsGeneration 2. These are local to the imported asset, not GUIDs.
public static class ModelIds
{
    static long Hash(string type, string key, int occurrence = 0) => unchecked((long)
        XxHash64.HashToUInt64(Encoding.UTF8.GetBytes($"Type:{type}->{key}" + occurrence.ToString(CultureInfo.InvariantCulture))));

    public static long GameObject(string path) => Hash("GameObject", "//RootNode/root" + path);
    public static long Component(string path, string type) => Hash(type, "//RootNode/root" + path + "/" + type);
    public static long Mesh(string name, int occurrence = 0) => Hash("Mesh", name, occurrence);
    public static long Instance(long source, long instance) => (source ^ instance) & long.MaxValue;
}

public sealed record ModelObject(string Path, string Type, long FileId);
public sealed record FbxModel(SceneDocument Scene, IReadOnlyList<ModelObject> Objects)
{
    public static FbxModel Read(string file)
    {
        if (!Path.GetExtension(file).Equals(".fbx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected .fbx");
        using var input = File.OpenRead(file);
        using var meta = File.OpenRead(file + ".meta");
        var asset = new UnityAsset(file, null, UnityYamlFile.Read(meta));
        var importer = (YamlMapping)((YamlMapping)asset.Metadata!.Documents.Single().Root).Values("ModelImporter").Single();
        var settings = (YamlMapping)importer.Values("meshes").Single();
        string? Setting(string key) => (settings.Values(key).SingleOrDefault() as YamlScalar)?.Value;
        if (Setting("fileIdsGeneration") != "2" || Setting("addColliders") == "1" ||
            Setting("bakeAxisConversion") == "1" || Setting("nodeNameCollisionStrategy") == "0" ||
            importer.Values("internalIDToNameTable").SingleOrDefault() is YamlSequence { Items.Count: > 0 })
            throw new NotSupportedException("Unsupported ModelImporter identity or conversion settings.");

        using var context = new AssimpContext();
        context.SetConfig(new FBXPreservePivotsConfig(false));
        var source = context.ImportFileFromStream(input, PostProcessSteps.None, "fbx");
        if (source.Cameras.Count != 0 || source.Lights.Count != 0 || source.Meshes.Any(m => m.HasBones))
            throw new NotSupportedException("This projection supports static FBX hierarchies only.");
        if (source.Animations.Count != 0 || source.Materials.Any(m => m.Name != "DefaultMaterial") ||
            importer.Values("externalObjects").SingleOrDefault() is YamlMapping { Entries.Count: > 0 })
            throw new NotSupportedException("Animated models and imported or remapped materials are unsupported.");
        var result = new SceneDocument { AssetGuid = asset.Guid! };
        var objects = new List<ModelObject>();
        var meshNames = new HashSet<string>();
        double Metadata(string key, double fallback) => source.Metadata.TryGetValue(key, out var entry)
            ? Convert.ToDouble(entry.Data, CultureInfo.InvariantCulture) : fallback;
        if (Metadata("UpAxis", 1) != 1 || Metadata("UpAxisSign", 1) != 1 || Metadata("CoordAxis", 0) != 0)
            throw new NotSupportedException("Expected a Y-up model.");
        float units = float.Parse(Setting("globalScale") ?? "1", CultureInfo.InvariantCulture);
        if (Setting("useFileScale") != "0") units *= (float)Metadata("UnitScaleFactor", 1) / 100;
        var root = source.RootNode;
        if (root.ChildCount == 1 && Setting("preserveHierarchy") != "1") root = root.Children[0];

        void Visit(Node node, string name, string path, string? parent)
        {
            var go = ModelIds.GameObject(path);
            var tr = ModelIds.Component(path, "Transform");
            objects.Add(new(path, "GameObject", go));
            objects.Add(new(path, "Transform", tr));
            var item = result.AddNode(FormattableString.Invariant($"unity:{go}:{tr}"), name, parent);
            var matrix = Matrix4x4.Transpose(node.Transform);
            if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position))
                throw new NotSupportedException("Non-decomposable FBX transform.");
            item.LocalPosition = new Vector3(-position.X, position.Y, position.Z) * units;
            item.LocalScale = scale;
            item.LocalRotation = new Quaternion(rotation.X, -rotation.Y, -rotation.Z, rotation.W);
            // Axis adjustment is applied to the top-level FBX models, never the synthetic parent.
            if (node.Parent == source.RootNode && Metadata("FrontAxisSign", 1) == -1)
                item.LocalRotation = new Quaternion(0, 0, 1, 0) * item.LocalRotation;
            if (node.MeshCount > 0)
            {
                if (node.MeshCount != 1 || !meshNames.Add(node.Name))
                    throw new NotSupportedException("Ambiguous mesh identity.");
                var mesh = ModelIds.Mesh(node.Name);
                var filter = ModelIds.Component(path, "MeshFilter");
                var renderer = ModelIds.Component(path, "MeshRenderer");
                objects.Add(new(node.Name, "Mesh", mesh));
                objects.Add(new(path, "MeshFilter", filter));
                objects.Add(new(path, "MeshRenderer", renderer));
                item.AddComponent(33, filter, "MeshFilter", ("m_Mesh", Reference(mesh, asset.Guid)));
                item.AddComponent(23, renderer, "MeshRenderer", ("m_Enabled", Text("1")),
                    ("m_Materials", Sequence(Reference(10303, "0000000000000000f000000000000000", 0))));
            }
            var seen = new HashSet<string>();
            var children = node.Children.Select(child =>
            {
                string unique = child.Name;
                if (string.IsNullOrEmpty(unique) || unique.Contains('/')) throw new NotSupportedException("Ambiguous path.");
                for (int n = 1; !seen.Add(unique); n++) unique = child.Name + " " + n.ToString(CultureInfo.InvariantCulture);
                return (Child: child, Name: unique);
            }).ToList();
            if (Setting("sortHierarchyByName") == "1")
                children.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var child in children) Visit(child.Child, child.Name, path + "/" + child.Name, item.Id);
        }
        Visit(root, Path.GetFileNameWithoutExtension(file), "", null);
        if (objects.Select(o => o.FileId).Distinct().Count() != objects.Count)
            throw new InvalidDataException("Model fileID collision.");
        result.Validate();
        return new(result, objects);
    }
}
