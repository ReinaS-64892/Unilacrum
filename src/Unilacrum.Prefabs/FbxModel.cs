// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Numerics;
using Assimp;
using Assimp.Configs;
using Unilacrum.Importers;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

// Observed for fileIdsGeneration 2. These are local to the imported asset, not GUIDs.
public static class ModelIds
{
    public static long GameObject(string path) => ImportedObjectIds.FileId("GameObject", "//RootNode/root" + path);
    public static long Component(string path, string type) => ImportedObjectIds.FileId(type, "//RootNode/root" + path + "/" + type);
    public static long Mesh(string name, int occurrence = 0) => ImportedObjectIds.FileId("Mesh", name, occurrence);
    public static long AnimationClip(string name, int occurrence = 0) => ImportedObjectIds.FileId("AnimationClip", name, occurrence);
    public static long Instance(long source, long instance) => ImportedObjectIds.Instance(source, instance);
}

public sealed record ModelObject(string Path, string Type, long FileId);
public sealed record FbxModel(SceneDocument Scene, IReadOnlyList<ModelObject> Objects)
{
    public static FbxModel Read(string file)
    {
        ValidateExtension(file);
        using var input = File.OpenRead(file);
        var asset = new UnityAsset(file, null, ReadMetadata(file));
        var importer = (YamlMapping)((YamlMapping)asset.Metadata!.Documents.Single().Root).Values("ModelImporter").Single();
        var settings = (YamlMapping)importer.Values("meshes").Single();
        string? Setting(string key) => GetSetting(settings, key);
        if (Setting("fileIdsGeneration") != "2" || Setting("nodeNameCollisionStrategy") == "0")
            throw new NotSupportedException("Unsupported ModelImporter identity or conversion settings.");
        var ids = new FbxObjectIds(asset.Metadata);

        var source = ReadSource(input, PostProcessSteps.None);
        CheckStaticHierarchy(source, settings);
        if (source.Animations.Count != 0 || source.Materials.Any(m => m.Name != "DefaultMaterial") ||
            importer.Values("externalObjects").SingleOrDefault() is YamlMapping { Entries.Count: > 0 })
            throw new NotSupportedException("Animated models and imported or remapped materials are unsupported.");
        var result = new SceneDocument { AssetGuid = asset.Guid! };
        var objects = new List<ModelObject>();
        var meshNames = new HashSet<string>();
        float units = Units(source, settings);
        var root = ModelRoot(source, settings);
        var axes = ReadAxes(source, settings);
        var names = FbxNodeNames.Resolve(root, n => n.Name, n => n.Children, false);

        void Visit(Node node, string name, string path, string? parent)
        {
            var go = ids.GameObject(path);
            var tr = ids.Component(path, 4, "Transform");
            objects.Add(new(path, "GameObject", go));
            objects.Add(new(path, "Transform", tr));
            var item = result.AddNode(FormattableString.Invariant($"unity:{go}:{tr}"), name, parent);
            SetTransform(item, node, source, units, axes);
            if (node.MeshCount > 0)
            {
                if (SelectedMeshIndices(source, node).Count != 1 || !meshNames.Add(node.Name))
                    throw new NotSupportedException("Ambiguous mesh identity.");
                var mesh = ids.Mesh(node.Name);
                var filter = ids.Component(path, 33, "MeshFilter");
                var renderer = ids.Component(path, 23, "MeshRenderer");
                objects.Add(new(node.Name, "Mesh", mesh));
                objects.Add(new(path, "MeshFilter", filter));
                objects.Add(new(path, "MeshRenderer", renderer));
                item.AddComponent(33, filter, "MeshFilter", ("m_Mesh", Reference(mesh, asset.Guid)));
                item.AddComponent(23, renderer, "MeshRenderer", ("m_Enabled", Text("1")),
                    ("m_Materials", Sequence(Reference(10303, "0000000000000000f000000000000000", 0))));
                if (Setting("addColliders") == "1")
                {
                    long collider = ids.Component(path, 64, "MeshCollider");
                    objects.Add(new(path, "MeshCollider", collider));
                    item.AddComponent(64, collider, "MeshCollider", ("m_Enabled", Text("1")),
                        ("m_IsTrigger", Text("0")), ("m_Convex", Text("0")), ("m_CookingOptions", Text("30")),
                        ("m_Mesh", Reference(mesh, asset.Guid)));
                }
            }
            IEnumerable<Node> children = node.Children;
            if (Setting("sortHierarchyByName") != "0") children = children.OrderBy(c => names[c], FbxNodeNames.Order);
            foreach (var child in children)
            {
                string unique = names[child];
                if (unique.Contains('/')) throw new NotSupportedException("Ambiguous path.");
                Visit(child, unique, path + "/" + unique, item.Id);
            }
        }
        Visit(root, Path.GetFileNameWithoutExtension(file), "", null);
        if (objects.Select(o => o.FileId).Distinct().Count() != objects.Count)
            throw new InvalidDataException("Model fileID collision.");
        result.Validate();
        return new(result, objects);
    }

    public static SceneDocument ImportStatic(string file)
    {
        ValidateExtension(file);
        using var input = File.OpenRead(file);
        var (settings, tangentSpace, _, _, avatar, materialMode, readable, _) = ImportSettings(file);
        bool importNormals = GetSetting(tangentSpace, "normalImportMode") != "2";
        bool importTangents = importNormals && GetSetting(tangentSpace, "tangentImportMode") != "2";
        var steps = PostProcessSteps.Triangulate;
        if (importNormals) steps |= PostProcessSteps.GenerateNormals;
        var source = ReadSource(input, steps);
        float units = Units(source, settings);
        if (!(units > 0) || !float.IsFinite(units)) throw new InvalidDataException("Invalid FBX scale.");
        bool sortChildren = (GetSetting(settings, "sortHierarchyByName") ?? "1") == "1";
        return Project(source, ModelRoot(source, settings), Path.GetFileNameWithoutExtension(file),
            units, importNormals, importTangents, sortChildren, fbx: true, swapUVs: GetSetting(settings, "swapUVChannels") == "1",
            settings: settings, avatar: avatar, importMaterials: materialMode != "0", readable: readable);
    }

    private static IReadOnlyList<int> SelectedMeshIndices(Scene source, Node node)
    {
        if (node.MeshCount <= 1) return node.MeshIndices;
        // Assimp splits one FBX geometry by material, retaining its name on each part.
        // Only separate geometry names distinguish attributes in this projection.
        var groups = node.MeshIndices.GroupBy(i => source.Meshes[i].Name).ToArray();
        if (groups.Length == 1) return node.MeshIndices;
        int selected = node.Metadata.TryGetValue("DefaultAttributeIndex", out var entry) &&
            entry.Data is int index && (uint)index < (uint)groups.Length ? index : 0;
        return groups[selected].ToArray();
    }

    internal static SceneDocument Project(Scene source, Node root, string rootName, float units,
        bool importNormals, bool importTangents, bool sortChildren, bool fbx, bool swapUVs = false, YamlMapping? settings = null,
        RigSettings? avatar = null, bool importMaterials = true, bool readable = true)
    {
        CheckStaticHierarchy(source, settings);
        if (source.HasAnimations || source.Meshes.Any(mesh => mesh.HasMeshAnimationAttachments))
            throw new NotSupportedException("Animated or morphed models are unsupported.");
        if (importMaterials && source.HasTextures) throw new NotSupportedException("Textured materials are unsupported.");
        FbxAxes? axes = fbx ? ReadAxes(source, settings) : null;
        var colors = importMaterials ? source.Materials.Select(DiffuseColor).ToArray() : new[] { Vector3.One };
        var result = new SceneDocument();
        var meshes = new HashSet<string>();
        var materials = new HashSet<int>();
        var names = fbx ? FbxNodeNames.Resolve(source.RootNode, n => n.Name, n => n.Children,
            GetSetting(settings, "nodeNameCollisionStrategy") == "0") : null;
        var lodNodes = new Dictionary<Node, SceneNode>();
        string Label(Node node) => names == null ? node.Name : names[node];

        var meshNames = fbx ? FbxNodeNames.MeshNames(root, n => n.Children,
            n => n.HasMeshes ? SelectedMeshIndices(source, n)[0] : -1, Label) : null;

        void Visit(Node node, string name, string? parent)
        {
            var item = result.AddNode(FormattableString.Invariant($"node-{result.Nodes.Count}"), name, parent);
            SetTransform(item, node, source, units, axes);
            if (node.HasMeshes)
            {
                var indices = fbx ? SelectedMeshIndices(source, node) : node.MeshIndices;
                var meshId = "mesh-" + string.Join("-", indices.Select(index => index.ToString(CultureInfo.InvariantCulture)));
                var nodeMeshes = indices.Select(index => source.Meshes[index]).ToArray();
                if (meshes.Add(meshId))
                    AddMesh(result, meshId, nodeMeshes, units, importNormals, importTangents, swapUVs, axes,
                        readable, settings, meshNames?[indices[0]]);
                var materialIds = new List<string>(nodeMeshes.Length);
                foreach (var mesh in nodeMeshes)
                {
                    int index = importMaterials ? mesh.MaterialIndex : 0;
                    if ((uint)index >= (uint)colors.Length) throw new InvalidDataException("Invalid model material index.");
                    var materialId = FormattableString.Invariant($"material-{index}");
                    if (materials.Add(index)) result.AddHdrMaterial(materialId, colors[index]);
                    materialIds.Add(materialId);
                }
                item.MeshId = meshId;
                if (fbx && name.Contains("_LOD", StringComparison.Ordinal)) lodNodes.Add(node, item);
                item.MeshCollider = GetSetting(settings, "addColliders") == "1";
                item.SetMaterials(materialIds);
            }
            IEnumerable<Node> children = node.Children;
            if (sortChildren) children = children.OrderBy(Label, fbx ? FbxNodeNames.Order : StringComparer.Ordinal);
            foreach (var child in children) Visit(child, Label(child), item.Id);
        }

        Visit(root, rootName, null);
        if (fbx) ImportLods(result, settings, root, n => n.Children, lodNodes);
        avatar?.Apply(result);
        result.Validate();
        return result;
    }

    internal static void ImportLods<T>(SceneDocument result, YamlMapping? settings, T root,
        Func<T, IEnumerable<T>> children, Dictionary<T, SceneNode> candidates) where T : notnull
    {
        // ModelImporter groups named renderers across the whole model, regardless of prefix.
        var levels = new SortedDictionary<int, List<string>>();
        if (candidates.Count < 2) return;
        // Renderer order follows depth-first FBX connections before hierarchy sorting.
        var pending = new Stack<T>();
        pending.Push(root);
        while (pending.TryPop(out var current))
        {
            foreach (var child in children(current).Reverse()) pending.Push(child);
            if (!candidates.TryGetValue(current, out var node)) continue;
            int marker = node.Name.IndexOf("_LOD", StringComparison.Ordinal);
            var suffix = node.Name.AsSpan(marker + 4).TrimStart(' ');
            int digits = !suffix.IsEmpty && suffix[0] is '+' or '-' ? 1 : 0;
            while (digits < suffix.Length && char.IsAsciiDigit(suffix[digits])) digits++;
            if (!int.TryParse(suffix[..digits], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int index)
                || index is < 0 or >= 8) continue;
            if (!levels.TryGetValue(index, out var ids)) levels[index] = ids = new List<string>();
            ids.Add(node.Id);
        }
        if (levels.Count < 2 || levels.Keys.Last() != levels.Count - 1) return;
        var heights = settings?.Values("lODScreenPercentages").SingleOrDefault() as YamlSequence;
        float Height(int index)
        {
            // Unity resets the entire list when the number of levels changes.
            if (heights == null || heights.Items.Count != levels.Count)
                return index == levels.Count - 1 ? .01f : .25f / (1 << index);
            if (heights.Items[index] is not YamlScalar scalar ||
                !float.TryParse(scalar.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float height))
                throw new InvalidDataException("Invalid FBX LOD screen percentage.");
            return height;
        }
        result.Roots.Single().SetLods(levels.Select(pair => new SceneLod(Height(pair.Key), pair.Value)));
    }

    private static void AddMesh(SceneDocument scene, string id, IReadOnlyList<Mesh> meshes, float units,
        bool importNormals, bool importTangents, bool swapUVs, FbxAxes? axes, bool readable, YamlMapping? settings, string? meshName)
    {
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        var indexCounts = new List<int>(meshes.Count);
        var normals = importNormals ? new List<Vector3>() : null;
        var tangents = importTangents ? new List<Vector4>() : null;
        var colors = meshes[0].HasVertexColors(0) ? new List<Vector4>() : null;
        var uvs = new Dictionary<int, List<Vector2>>();
        for (int channel = 0; channel < 8; channel++)
            if (meshes[0].HasTextureCoords(channel)) uvs.Add(channel, new List<Vector2>());
        swapUVs = swapUVs && uvs.ContainsKey(0) && uvs.ContainsKey(1);
        foreach (var mesh in meshes)
        {
            if (mesh.VertexColorChannelCount > 1)
                throw new NotSupportedException("Only one vertex color channel is supported.");
            if (mesh.HasVertexColors(0) != (colors != null))
                throw new NotSupportedException("Merged model meshes must have matching vertex channels.");
            if (normals != null && mesh.Normals.Count != mesh.VertexCount ||
                mesh.HasTangentBasis && (mesh.Tangents.Count != mesh.VertexCount || mesh.BiTangents.Count != mesh.VertexCount) ||
                colors != null && mesh.VertexColorChannels[0].Count != mesh.VertexCount)
                throw new InvalidDataException("Expected one FBX channel entry per vertex.");
            for (int channel = 0; channel < 8; channel++)
            {
                uvs.TryGetValue(channel, out var output);
                if (mesh.HasTextureCoords(channel) != (output != null))
                    throw new NotSupportedException("Merged model meshes must have matching UV channels.");
                if (output == null) continue;
                if (mesh.UVComponentCount[channel] != 2)
                    throw new NotSupportedException("Only 2D UV coordinates are supported.");
                var coordinates = mesh.TextureCoordinateChannels[channel];
                if (coordinates.Count != mesh.VertexCount)
                    throw new InvalidDataException("Expected one FBX UV entry per vertex.");
                output.AddRange(coordinates.Select(uv => new Vector2(uv.X, uv.Y)));
            }

            int start = vertices.Count;
            vertices.AddRange(mesh.Vertices.Select(vertex => ReflectX(vertex) * units));
            normals?.AddRange(mesh.Normals.Select(ReflectX));
            colors?.AddRange(mesh.VertexColorChannels[0]);

            int firstIndex = triangles.Count;
            foreach (var face in mesh.Faces)
            {
                if (face.IndexCount != 3)
                    throw new NotSupportedException("Only triangle mesh geometry is supported.");
                foreach (int index in face.Indices)
                    if (index < 0 || index >= mesh.VertexCount)
                        throw new InvalidDataException("Invalid FBX face index.");
                triangles.Add(start + face.Indices[0]);
                triangles.Add(start + face.Indices[2]);
                triangles.Add(start + face.Indices[1]);
            }
            indexCounts.Add(triangles.Count - firstIndex);
            if (tangents != null) AddTangents(mesh, tangents, swapUVs);
        }
        if (swapUVs) (uvs[0], uvs[1]) = (uvs[1], uvs[0]);
        bool wide = GetSetting(settings, "indexFormat") == "2";
        if (settings != null && GetSetting(settings, "generateSecondaryUV") == "1")
        {
            var map = SecondaryUV.Generate(settings, vertices, triangles, [], out var lightmap);
            List<T> Remap<T>(List<T> values) => map.Select(i => values[i]).ToList();
            vertices = Remap(vertices);
            if (normals != null) normals = Remap(normals);
            if (tangents != null) tangents = Remap(tangents);
            if (colors != null) colors = Remap(colors);
            foreach (int channel in uvs.Keys.ToArray()) uvs[channel] = Remap(uvs[channel]);
            uvs[1] = lightmap.ToList();
        }
        uvs.Remove(0, out var uv0);
        var additionalUVs = uvs.Count == 0 ? null :
            uvs.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Vector2>)pair.Value);
        if (axes is { Bake: true } basis)
            basis.BakeMesh(vertices, normals, tangents, triangles, uv0 == null && meshes.All(m => !m.HasTangentBasis));
        scene.AddMesh(id, vertices, triangles, normals, tangents, colors, uv0,
            indexCounts.Count == 1 ? null : indexCounts, additionalUVs, null, readable, wide, meshName);
    }

    private static void AddTangents(Mesh mesh, List<Vector4> output, bool swapUVs)
    {
        var u = new Vector3[mesh.VertexCount];
        var v = new Vector3[mesh.VertexCount];
        if (mesh.HasTangentBasis && !swapUVs)
        {
            mesh.Tangents.CopyTo(u);
            mesh.BiTangents.CopyTo(v);
        }
        else if (mesh.HasTextureCoords(0))
        {
            // Derive both axes from the same UVs we export, before reflecting X.
            var uv = mesh.TextureCoordinateChannels[swapUVs ? 1 : 0];
            foreach (var face in mesh.Faces)
            {
                int a = face.Indices[0], b = face.Indices[1], c = face.Indices[2];
                var ab = mesh.Vertices[b] - mesh.Vertices[a];
                var ac = mesh.Vertices[c] - mesh.Vertices[a];
                var st = uv[b] - uv[a];
                var pq = uv[c] - uv[a];
                float det = st.X * pq.Y - st.Y * pq.X;
                if (MathF.Abs(det) < 1e-12f) continue;
                var du = (ab * pq.Y - ac * st.Y) / det;
                var dv = (ac * st.X - ab * pq.X) / det;
                foreach (int i in face.Indices)
                {
                    u[i] += du;
                    v[i] += dv;
                }
            }
        }
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            var normal = Vector3.Normalize(ReflectX(mesh.Normals[i]));
            var tangent = ReflectX(u[i]);
            tangent -= normal * Vector3.Dot(normal, tangent);
            if (tangent.LengthSquared() < 1e-12f)
            {
                var axis = MathF.Abs(normal.Y) < .999f ? Vector3.UnitY : Vector3.UnitX;
                tangent = Vector3.Cross(axis, normal);
            }
            tangent = Vector3.Normalize(tangent);
            float orientation = Vector3.Dot(Vector3.Cross(normal, tangent), ReflectX(v[i]));
            output.Add(new Vector4(tangent, orientation > 0 ? 1 : -1));
        }
    }

    private static Vector3 ReflectX(Vector3 value) => new(-value.X, value.Y, value.Z);

    private static Vector3 DiffuseColor(Material material)
    {
        if (material.GetAllMaterialTextures().Any())
            throw new NotSupportedException("Textured materials are unsupported.");
        var color = material.ColorDiffuse;
        if (material.Opacity != 1 || material.TransparencyFactor != 0 || color.W != 1 || material.BlendMode != BlendMode.Default)
            throw new NotSupportedException("Transparent materials are unsupported.");
        if (material.Name == "DefaultMaterial") return Vector3.One;
        if (!material.HasColorDiffuse) throw new NotSupportedException("Expected a diffuse material color.");
        return new Vector3(color.X, color.Y, color.Z);
    }

    internal sealed record MaterialLink(string Guid, long FileId, int Type);

    internal sealed record ClipRange(string Name, string Take, double First, double Last, bool LoopTime,
        IReadOnlyList<ClipEvent> Events, SceneAnimationMask? Mask, IReadOnlyList<AnimatorCurve> NormalizedCurves,
        RootMotionSettings RootSettings, bool LoopPose, float CycleOffset, double? AdditiveFrame, ClipWrap WrapMode);

    static RootMotionSettings ReadRootSettings(YamlMapping clip)
    {
        bool Flag(string key, bool fallback = false) => GetSetting(clip, key) switch
        {
            null => fallback, "0" => false, "1" => true,
            _ => throw new InvalidDataException($"Invalid clip {key}.")
        };
        float Offset(string key) =>
            float.TryParse(GetSetting(clip, key) ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                ? value : throw new InvalidDataException($"Invalid clip {key}.");
        return new RootMotionSettings(Flag("loopBlendOrientation"), Flag("loopBlendPositionY"),
            Flag("loopBlendPositionXZ"), Flag("keepOriginalOrientation"), Flag("keepOriginalPositionY", true),
            Flag("keepOriginalPositionXZ"), Offset("orientationOffsetY"), Offset("level"),
            Flag("mirror"), Flag("heightFromFeet"));
    }

    internal sealed record ClipEvent(double NormalizedTime, string Function, string Text, float Number, int Integer,
        bool Optional, long FileId, string? Guid, int Type)
    {
        public SceneAnimationEvent AtDuration(double duration) => new(NormalizedTime * duration, Function, Text,
            Number, Integer, Optional, FileId, Guid, Type);
    }

    static (long Id, string? Guid, int Type) ReadClipReference(YamlMapping entry, string key)
    {
        if (entry.Values(key).SingleOrDefault() is not { } value) return default;
        if (value is not YamlMapping link) throw new InvalidDataException($"Expected {key} reference.");
        if (GetSetting(link, "instanceID") == "0") return default;
        if (!long.TryParse(GetSetting(link, "fileID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ||
            !int.TryParse(GetSetting(link, "type") ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture, out int type))
            throw new InvalidDataException($"Invalid {key} reference.");
        return (id, GetSetting(link, "guid"), type);
    }

    static IEnumerable<AnimatorCurve> ReadCurves(YamlMapping clip)
    {
        static int Integer(YamlMapping map, string key, int fallback = 0) =>
            GetSetting(map, key) is not string text ? fallback :
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value : throw new InvalidDataException($"Invalid curve {key}.");

        static float Number(YamlMapping map, string key) =>
            float.TryParse(GetSetting(map, key) ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                ? value : throw new InvalidDataException($"Invalid curve {key}.");

        if (clip.Values("curves").SingleOrDefault() is not { } curves) yield break;
        if (curves is not YamlSequence list) throw new InvalidDataException("Expected clip curve list.");
        foreach (var item in list.Items)
        {
            if (item is not YamlMapping entry || GetSetting(entry, "name") is not string name ||
                entry.Values("curve").SingleOrDefault() is not YamlMapping curve ||
                curve.Values("curve").SingleOrDefault() is not YamlSequence keys)
                throw new InvalidDataException("Invalid clip curve.");
            var samples = new List<AnimatorKey>();
            foreach (var value in keys.Items)
            {
                if (value is not YamlMapping key ||
                    !double.TryParse(GetSetting(key, "time"), NumberStyles.Float, CultureInfo.InvariantCulture, out double time))
                    throw new InvalidDataException("Invalid clip curve key.");
                samples.Add(new AnimatorKey(time, Number(key, "value"), Number(key, "inSlope"), Number(key, "outSlope"),
                    Integer(key, "tangentMode"), (CurveWeights)Integer(key, "weightedMode"),
                    Number(key, "inWeight"), Number(key, "outWeight")));
            }
            yield return new AnimatorCurve(name, samples, (CurveWrap)Integer(curve, "preInfinity", 2),
                (CurveWrap)Integer(curve, "postInfinity", 2));
        }
    }

    static SceneAnimationMask? ReadMask(YamlMapping clip)
    {
        var mode = GetSetting(clip, "maskType") switch
        {
            null or "3" => AnimationMaskMode.None,
            "0" or "2" => AnimationMaskMode.CreateFromThisModel,
            "1" => AnimationMaskMode.CopyFromOther,
            _ => throw new InvalidDataException("Invalid clip mask mode.")
        };
        var body = Enumerable.Repeat(true, SceneAnimationMask.BodyPartCount).ToArray();
        if (GetSetting(clip, "bodyMask") is { Length: > 0 } hex)
        {
            if (hex.Length != body.Length * 8 || !hex.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid clip body mask.");
            var bytes = Convert.FromHexString(hex);
            for (int i = 0; i < body.Length; i++)
                body[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i * 4)) != 0;
        }
        var paths = new List<(string, float)>();
        if (clip.Values("transformMask").SingleOrDefault() is { } entries)
        {
            if (entries is not YamlSequence list) throw new InvalidDataException("Expected transform mask list.");
            foreach (var item in list.Items)
            {
                if (item is not YamlMapping entry ||
                    !float.TryParse(GetSetting(entry, "weight"), NumberStyles.Float, CultureInfo.InvariantCulture, out float weight))
                    throw new InvalidDataException("Invalid transform mask entry.");
                paths.Add((GetSetting(entry, "path") ?? "", weight));
            }
        }
        var (id, guid, type) = ReadClipReference(clip, "maskSource");
        if (mode == AnimationMaskMode.None && paths.Count == 0 && body.All(active => active) && id == 0 && guid == null)
            return null;
        return new SceneAnimationMask(mode, body, paths, id, guid, type);
    }

    static IEnumerable<ClipEvent> ReadEvents(YamlMapping clip)
    {
        if (clip.Values("events").SingleOrDefault() is not { } events) yield break;
        if (events is not YamlSequence list) throw new InvalidDataException("Expected clip event list.");
        foreach (var item in list.Items)
        {
            if (item is not YamlMapping entry ||
                !double.TryParse(GetSetting(entry, "time"), NumberStyles.Float, CultureInfo.InvariantCulture, out double time) ||
                !double.IsFinite(time) ||
                !float.TryParse(GetSetting(entry, "floatParameter") ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out float number) ||
                !float.IsFinite(number) ||
                !int.TryParse(GetSetting(entry, "intParameter") ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture, out int integer))
                throw new InvalidDataException("Invalid clip event.");
            bool optional = GetSetting(entry, "messageOptions") switch
            {
                null or "0" => false, "1" => true, _ => throw new InvalidDataException("Invalid event message options.")
            };
            var (id, guid, type) = ReadClipReference(entry, "objectReferenceParameter");
            yield return new ClipEvent(time, GetSetting(entry, "functionName") ?? "", GetSetting(entry, "data") ?? "",
                number, integer, optional, id, guid, type);
        }
    }
    internal sealed record RigSettings(string Name, string Motion, string? SourceGuid = null, long FileId = 0, int Type = 3, YamlMapping? Humanoid = null)
    {
        internal string[]? ExposedPaths { get; init; }

        internal void Apply(SceneDocument scene)
        {
            var root = scene.Nodes.Single(n => n.ParentId == null);
            bool cull = scene.Nodes.Any(n => n.Deformation != null);
            if (Humanoid != null && SourceGuid != null)
                root.SetHumanoidAvatarSource(SourceGuid, FileId, Type, FbxHumanoid.ReadDescription(Humanoid));
            else if (Humanoid != null)
                root.HumanoidAvatar = FbxHumanoid.ReadAvatar(Humanoid, scene, Name, cull);
            else if (SourceGuid != null) root.SetGenericAvatarSource(SourceGuid, FileId, Type);
            else root.GenericAvatar = new SceneGenericAvatar(Name, Motion, cull);
            if (root.GenericAvatar != null || root.HumanoidAvatar != null)
                root.OptimizedHierarchyPaths = ExposedPaths;
        }
    }

    internal sealed record AnimationSettings(bool Enabled, IReadOnlyList<ClipRange> Clips, double ReductionError = .005, string MotionNode = "", bool Constraints = false,
        bool CustomProperties = false, bool Legacy = false, ClipWrap WrapMode = ClipWrap.Default, int LegacyGeneration = 4);

    static ClipWrap ReadWrap(string? value) => value switch
    {
        null or "0" => ClipWrap.Default, "1" => ClipWrap.Once, "2" => ClipWrap.Loop,
        "4" => ClipWrap.PingPong, "8" => ClipWrap.ClampForever,
        _ => throw new InvalidDataException("Invalid animation wrap mode.")
    };

    private static AnimationSettings ReadAnimationSettings(YamlMapping importer)
    {
        if (GetSetting(importer, "importAnimation") == "0" || GetSetting(importer, "animationType") == "0")
            return new(false, Array.Empty<ClipRange>());
        var settings = importer.Values("animations").SingleOrDefault() as YamlMapping;
        var clips = new List<ClipRange>();
        var ranges = settings?.Values("clipAnimations").SingleOrDefault();
        if (ranges != null && ranges is not YamlSequence)
            throw new InvalidDataException("Expected ModelImporter clip list.");
        if (ranges is YamlSequence list)
        {
            foreach (var item in list.Items)
            {
                if (item is not YamlMapping clip || GetSetting(clip, "name") is not string name ||
                    !double.TryParse(GetSetting(clip, "firstFrame"), NumberStyles.Float, CultureInfo.InvariantCulture, out var first) ||
                    !double.TryParse(GetSetting(clip, "lastFrame"), NumberStyles.Float, CultureInfo.InvariantCulture, out var last) ||
                    !double.IsFinite(first) || !double.IsFinite(last) || first > last)
                    throw new InvalidDataException("Invalid ModelImporter clip range.");
                if (!float.TryParse(GetSetting(clip, "cycleOffset") ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture,
                    out float offset) || !float.IsFinite(offset))
                    throw new InvalidDataException("Invalid clip cycle offset.");
                bool loopPose = GetSetting(clip, "loopBlend") switch
                {
                    null or "0" => false, "1" => true, _ => throw new InvalidDataException("Invalid Loop Pose flag.")
                };
                double? reference = GetSetting(clip, "hasAdditiveReferencePose") switch
                {
                    null or "0" => null,
                    "1" when double.TryParse(GetSetting(clip, "additiveReferencePoseFrame") ?? "0", NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double frame) && double.IsFinite(frame) => frame,
                    _ => throw new InvalidDataException("Invalid additive reference pose.")
                };
                clips.Add(new ClipRange(name, GetSetting(clip, "takeName") ?? "", first, last,
                    GetSetting(clip, "loopTime") == "1", ReadEvents(clip).ToArray(), ReadMask(clip), ReadCurves(clip).ToArray(),
                    ReadRootSettings(clip), loopPose, offset, reference, ReadWrap(GetSetting(clip, "wrapMode"))));
            }
        }
        string motion = GetSetting(settings, "motionNodeName") ?? "";
        if (GetSetting(settings, "animationCompression") == "0") return new(true, clips, 0, motion);
        if (!double.TryParse(GetSetting(settings, "animationPositionError") ?? "0.5", NumberStyles.Float,
                CultureInfo.InvariantCulture, out double error) || !double.IsFinite(error) || error < 0)
            throw new InvalidDataException("Invalid animation position error.");
        return new(true, clips, error / 100, motion);
    }

    internal sealed record ModelSettings(YamlMapping? Meshes, YamlMapping? TangentSpace, AnimationSettings Animation,
        Dictionary<string, MaterialLink> Links, RigSettings? Avatar, string MaterialMode, bool Readable,
        bool ImportShapeWeights);

    internal static ModelSettings ImportSettings(string file, bool readModelExtras = false, bool geometryOnly = false)
    {
        YamlMapping? settings = null;
        YamlMapping? tangentSpace = null;
        bool readable = false;
        string materialMode = "2";
        RigSettings? avatar = null;
        var animation = new AnimationSettings(true, Array.Empty<ClipRange>());
        var links = new Dictionary<string, MaterialLink>(StringComparer.Ordinal);
        bool importShapeWeights = true;
        UnityYamlFile? metadata;
        try { metadata = ReadMetadata(file); }
        catch (FileNotFoundException) { metadata = null; }
        if (metadata != null)
        {
            if (metadata.Documents.SingleOrDefault()?.Root is not YamlMapping meta ||
                meta.Values("ModelImporter").SingleOrDefault() is not YamlMapping importer)
                throw new InvalidDataException("Expected ModelImporter metadata.");
            // Older saved importers default to zero initial weights. Fresh
            // imports use the FBX percentages, independent of animation clips.
            importShapeWeights = GetSetting(importer, "importBlendShapeDeformPercent") is { } flag
                ? flag != "0"
                : int.TryParse(GetSetting(importer, "serializedVersion"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int version) && version >= 22102;
            materialMode = GetSetting(importer.Values("materials").SingleOrDefault() as YamlMapping, "materialImportMode") ?? "2";
            var remaps = importer.Values("externalObjects").SingleOrDefault();
            if (remaps is YamlSequence list && readModelExtras)
            {
                foreach (var entry in list.Items)
                {
                    // A renderer may use just the Mesh subasset and supply
                    // its own material array. Keep the import mode (it affects
                    // submesh order) without resolving unused material links.
                    if (geometryOnly && entry is YamlMapping row &&
                        row.Values("first").SingleOrDefault() is YamlMapping source &&
                        GetSetting(source, "type") is "UnityEngine:Material" or "UnityEngine:Texture2D")
                        continue;
                    if (entry is not YamlMapping pair ||
                        pair.Values("first").SingleOrDefault() is not YamlMapping key ||
                        GetSetting(key, "type") != "UnityEngine:Material" ||
                        GetSetting(key, "name") is not string name ||
                        pair.Values("second").SingleOrDefault() is not YamlMapping value ||
                        GetSetting(value, "guid") is not string guid ||
                        !long.TryParse(GetSetting(value, "fileID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ||
                        !int.TryParse(GetSetting(value, "type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int type) ||
                        !links.TryAdd(name, new MaterialLink(guid, id, type)))
                        throw new NotSupportedException("Invalid or unsupported external model asset remap.");
                }
            }
            else if (remaps is YamlMapping { Entries.Count: > 0 } or YamlSequence { Items.Count: > 0 })
                throw new NotSupportedException("Remapped model assets are unsupported.");
            settings = importer.Values("meshes").SingleOrDefault() as YamlMapping;
            string rigType = GetSetting(importer, "animationType") ?? "2";
            bool generic = rigType == "2";
            if (generic && GetSetting(importer, "avatarSetup") == "1")
            {
                var description = importer.Values("humanDescription").SingleOrDefault() as YamlMapping;
                avatar = new RigSettings(Path.GetFileNameWithoutExtension(file) + "Avatar",
                    GetSetting(description, "rootMotionBoneName") ?? "");
            }
            else if (rigType is "2" or "3" && GetSetting(importer, "avatarSetup") == "2" &&
                importer.Values("lastHumanDescriptionAvatarSource").SingleOrDefault() is YamlMapping source &&
                GetSetting(source, "fileID") is string fileId && fileId != "0")
            {
                if (GetSetting(source, "guid") is not string guid ||
                    !long.TryParse(fileId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ||
                    !int.TryParse(GetSetting(source, "type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int type))
                    throw new InvalidDataException("Invalid ModelImporter avatar reference.");
                avatar = new RigSettings("", "", guid, id, type, generic ? null : importer);
            }
            // Unity 6000 treats NoAvatar and an omitted setup as CreateFromThisModel
            // for Humanoid only. CopyFromOther still requires its source.
            else if (rigType == "3" && GetSetting(importer, "avatarSetup") is null or "0" or "1")
                avatar = new RigSettings(Path.GetFileNameWithoutExtension(file) + "Avatar", "", Humanoid: importer);
            var options = importer.Values("animations").SingleOrDefault() as YamlMapping;
            if (avatar is { SourceGuid: null } && GetSetting(options, "optimizeGameObjects") == "1")
            {
                var paths = options!.Values("extraExposedTransformPaths").SingleOrDefault();
                avatar = avatar with { ExposedPaths = paths switch
                {
                    null => [],
                    YamlSequence exposed => exposed.Items.Select(item => item is YamlScalar path ? path.Value :
                        throw new InvalidDataException("Expected a transform path.")).ToArray(),
                    _ => throw new InvalidDataException("Expected a list of exposed transforms.")
                }};
            }
            readable = GetSetting(options, "isReadable") == "1";
            if (readModelExtras)
            {
                animation = ReadAnimationSettings(importer) with
                {
                    Legacy = rigType == "1",
                    LegacyGeneration = GetSetting(options, "legacyGenerateAnimations") switch
                    {
                        "0" => 0, "1" => 1, "2" => 2, "3" => 3, _ => 4
                    },
                    WrapMode = ReadWrap(GetSetting(options, "animationWrapMode")),
                    Constraints = GetSetting(options, "importConstraints") == "1",
                    CustomProperties = GetSetting(options, "importAnimatedCustomProperties") == "1"
                };
            }
            tangentSpace = importer.Values("tangentSpace").SingleOrDefault() as YamlMapping;
        }

        return new ModelSettings(settings, tangentSpace, animation, links, avatar, materialMode, readable, importShapeWeights);
    }

    private static void ValidateExtension(string file)
    {
        if (!Path.GetExtension(file).Equals(".fbx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected .fbx");
    }

    private static UnityYamlFile ReadMetadata(string file)
    {
        using var meta = File.OpenRead(file + ".meta");
        return UnityYamlFile.Read(meta);
    }

    private static Scene ReadSource(Stream input, PostProcessSteps steps)
    {
        using var context = new AssimpContext();
        context.SetConfig(new FBXPreservePivotsConfig(false));
        return context.ImportFileFromStream(input, steps, "fbx");
    }

    private static void CheckCameraAndLightImport(YamlMapping? settings, int cameras, int lights)
    {
        if (cameras != 0 && GetSetting(settings, "importCameras") != "0")
            throw new NotSupportedException("FBX camera import is unsupported.");
        if (lights != 0 && GetSetting(settings, "importLights") != "0")
            throw new NotSupportedException("FBX light import is unsupported.");
    }

    private static void CheckStaticHierarchy(Scene source, YamlMapping? settings)
    {
        CheckCameraAndLightImport(settings, source.Cameras.Count, source.Lights.Count);
        if (source.Meshes.Any(m => m.HasBones))
            throw new NotSupportedException("This projection supports static FBX hierarchies only.");
    }

    internal static string? GetSetting(YamlMapping? settings, string key) =>
        (settings?.Values(key).SingleOrDefault() as YamlScalar)?.Value;

    private static double Metadata(Scene source, string key, double fallback) => source.Metadata.TryGetValue(key, out var entry)
        ? Convert.ToDouble(entry.Data, CultureInfo.InvariantCulture) : fallback;

    private static FbxAxes ReadAxes(Scene source, YamlMapping? settings)
    {
        double Axis(string key, int fallback)
        {
            double index = Metadata(source, key, fallback);
            double sign = Metadata(source, key + "Sign", 1);
            if (index is not (0 or 1 or 2) || sign is not (-1 or 1))
                throw new NotSupportedException("Invalid FBX axis metadata.");
            return sign * (index + 1);
        }
        return new FbxAxes(Axis("CoordAxis", 0), Axis("UpAxis", 1), Axis("FrontAxis", 2),
            GetSetting(settings, "bakeAxisConversion") == "1");
    }

    private static float Units(Scene source, YamlMapping? settings)
    {
        float units = float.Parse(GetSetting(settings, "globalScale") ?? "1", CultureInfo.InvariantCulture);
        if (GetSetting(settings, "useFileScale") != "0") units *= (float)Metadata(source, "UnitScaleFactor", 1) / 100;
        return units;
    }

    private static Node ModelRoot(Scene source, YamlMapping? settings)
    {
        var root = source.RootNode;
        return root.ChildCount == 1 && GetSetting(settings, "preserveHierarchy") != "1" ? root.Children[0] : root;
    }

    private static void SetTransform(SceneNode item, Node node, Scene source, float units, FbxAxes? axes)
    {
        // Assimp may put its own axis conversion on the synthetic root. Unity leaves it at identity.
        if (axes.HasValue && node == source.RootNode) return;
        var matrix = Matrix4x4.Transpose(node.Transform);
        if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position))
            throw new NotSupportedException("Non-decomposable FBX transform.");
        position = ReflectX(position) * units;
        rotation = new Quaternion(rotation.X, -rotation.Y, -rotation.Z, rotation.W);
        if (axes is { } basis)
            basis.Transform(node.Parent == source.RootNode, ref position, ref rotation, ref scale);
        item.LocalPosition = position;
        item.LocalScale = scale;
        item.LocalRotation = rotation;
    }
}
