// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Numerics;
using Unilacrum.Yaml;
using StbImageSharp;

namespace Unilacrum.Prefabs;

/// <summary>Projects a standalone prefab's skinned geometry, rig and optional VRChat playback assets.</summary>
public sealed record AvatarPrefab(SceneDocument Scene, int OmittedScripts)
{
    // Retain the five-argument entry point for callers compiled before motion diagnostics.
    public static AvatarPrefab Import(string assets, string prefab, IModelImportBackend? backend,
        bool includePlayback, Action<string, int>? compileLilToon) =>
        Import(assets, prefab, backend, includePlayback, compileLilToon, null);

    /// <summary>Import a standalone avatar. Playback import is strict by default.
    /// Supply onUnresolvedMotion to report missing or mistyped fileID 7400000 motions and leave them empty.</summary>
    public static AvatarPrefab Import(string assets, string prefab, IModelImportBackend? backend = null,
        bool includePlayback = false, Action<string, int>? compileLilToon = null,
        Action<UnresolvedMotion>? onUnresolvedMotion = null)
    {
        if (!prefab.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .prefab input.");
        using var input = File.OpenRead(prefab);
        var yaml = new YamlAssetCache();
        var source = yaml.ReadScene(input);
        if (source.PrefabInstances.Count != 0 || source.Roots.Count() != 1)
            throw new NotSupportedException("Expected a standalone prefab.");
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false };
        assets = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assets));
        var packages = Path.Combine(assets, "..", "Packages");
        var folders = new List<string> { assets };
        if ((includePlayback || compileLilToon != null) && Directory.Exists(packages) &&
            (File.GetAttributes(packages) & FileAttributes.ReparsePoint) == 0)
            folders.Add(Path.GetFullPath(packages));
        foreach (var meta in folders.SelectMany(dir => Directory.EnumerateFiles(dir, "*.meta", options)))
        {
            var path = meta[..^5];
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".fbx" or ".obj" or ".mat" or ".png" or ".jpg" or ".jpeg" or ".tga") &&
                !(includePlayback && extension is (".controller" or ".anim" or ".mask" or ".asset" or ".dll")) &&
                !(compileLilToon != null && extension == ".shader")) continue;
            var guid = File.ReadLines(meta).FirstOrDefault(l => l.StartsWith("guid: ", StringComparison.Ordinal))?[6..].Trim();
            if (guid != null && !files.TryAdd(guid, path)) files[guid] = "";
        }
        string Resolve(string guid)
        {
            if (!files.TryGetValue(guid, out var path) || path.Length == 0 ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Missing or ambiguous avatar dependency.");
            return path;
        }

        var scene = new SceneDocument();
        string Texture(ComponentValue pointer)
        {
            var guid = pointer["guid"].Scalar;
            if (!scene.Textures.ContainsKey(guid))
            {
                string path = Resolve(guid);
                if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".tga"))
                    throw new NotSupportedException("Expected an external image.");
                AddImage(scene, guid, path, compileLilToon != null);
            }
            return guid;
        }
        var models = new Dictionary<string, (SceneDocument Scene, FbxObjectIds Ids)>();
        (SceneDocument Scene, FbxObjectIds Ids) Model(string guid)
        {
            if (models.TryGetValue(guid, out var model)) return model;
            string path = Resolve(guid);
            if (Path.GetExtension(path).ToLowerInvariant() is not (".fbx" or ".obj"))
                throw new NotSupportedException("Expected an external FBX or OBJ model.");
            model = ((backend ?? new UfbxBackend()).Import(path), FbxObjectIds.Read(path));
            models.Add(guid, model);
            return model;
        }

        var shaderCompiler = compileLilToon == null ? null : new ShaderLabCompiler(scene,
            Path.GetFullPath(Path.Combine(packages, "jp.lilxyzw.liltoon", "Shader")), Resolve, Texture, compileLilToon);

        string Material(ComponentValue reference)
        {
            string guid = reference["guid"].Scalar;
            string id = guid + "-" + reference["fileID"].Scalar;
            if (scene.Materials.ContainsKey(id)) return id;
            var path = Resolve(guid);
            if (!path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Expected an external material.");
            using var stream = File.OpenRead(path);
            var doc = yaml.ReadDocuments(stream).Documents.Single(d => d.FileId == Integer(reference["fileID"]));
            var material = ComponentValue.FromDocument(doc)["Material"];
            if (shaderCompiler != null)
            {
                string shaderGuid = material["m_Shader"]["guid"].Scalar;
                if (!shaderCompiler.IsLilToonShader(Resolve(shaderGuid)))
                    throw new NotSupportedException("Expected a ShaderLab file from Packages/jp.lilxyzw.liltoon/Shader.");
                string? reason = null;
                if (!shaderCompiler.TryAuthoredMaterial(id, material, shaderGuid, message => reason = message))
                    throw new NotSupportedException(reason ?? "Unsupported lilToon shader.");
                return id;
            }
            var saved = material["m_SavedProperties"];
            ComponentValue? Property(string list, string key) =>
                saved[list].Items.SelectMany(entry => entry.Values(key)).SingleOrDefault();
            var color = Property("m_Colors", "_Color") ?? Property("m_Colors", "_BaseColor");
            var tex = Property("m_TexEnvs", "_MainTex") ?? Property("m_TexEnvs", "_BaseMap");
            var bindings = new List<SceneTextureBinding>();
            if (tex != null && Integer(tex["m_Texture"]["fileID"]) != 0)
            {
                var image = Texture(tex["m_Texture"]);
                var file = Resolve(image);
                var scale = tex["m_Scale"];
                var offset = tex["m_Offset"];
                var uv = new Vector4(Float(scale, "x"), Float(scale, "y"), Float(offset, "x"), Float(offset, "y"));
                bindings.Add(new(image, "DiffuseColor", Path.GetFileName(file), "",
                    Matrix3x2.CreateScale(uv.X, uv.Y) * Matrix3x2.CreateTranslation(uv.Z, uv.W), uv));
            }
            scene.AddHdrMaterial(id, color == null ? Vector3.One :
                new(Float(color, "r"), Float(color, "g"), Float(color, "b")), bindings, color == null ? 1 : Float(color, "a"));
            return id;
        }

        var transforms = source.Nodes.ToDictionary(n => long.Parse(n.Id.Split(':')[2], CultureInfo.InvariantCulture));
        string Transform(ComponentValue pointer) => transforms.TryGetValue(Integer(pointer["fileID"]), out var node)
            && !pointer.Values("guid").Any() ? node.Id : throw new InvalidDataException("Invalid prefab bone.");
        int scripts = 0;
        foreach (var original in source.Validate())
        {
            var node = scene.AddNode(original.Id, original.Name, original.ParentId);
            node.LocalPosition = original.LocalPosition;
            node.LocalRotation = original.LocalRotation;
            node.LocalScale = original.LocalScale;
            node.Active = original.Active;
            node.Tag = original.Tag;
            node.Layer = original.Layer;
            node.StaticFlags = original.StaticFlags;
            if (original.LinkedRendering != null || original.MeshId.Length != 0)
                throw new NotSupportedException("Static renderers are unsupported.");
            foreach (var component in original.Components)
            {
                var p = component.Properties;
                if (component.ClassId == 114)
                {
                    if (includePlayback) continue;
                    if (node.ParentId == null && p.Values("ViewPosition").Any() && p.Values("lipSync").Any()
                        && p.Values("VisemeSkinnedMesh").Any())
                        node.AddSnapshot(Descriptor(p, source, Transform));
                    else scripts++;
                    continue;
                }
                if (component.ClassId == 95 && node.ParentId == null)
                {
                    var avatar = p["m_Avatar"];
                    if (Integer(avatar["fileID"]) == 0) continue;
                    var rigModel = Model(avatar["guid"].Scalar).Scene;
                    var rig = rigModel.Roots.Single();
                    node.HumanoidAvatar = rig.HumanoidAvatar?.WithModelPose(rigModel);
                    node.GenericAvatar = rig.GenericAvatar;
                    continue;
                }
                if (component.ClassId != 137 || node.MeshId.Length != 0)
                    throw new NotSupportedException("Expected one skinned renderer per mesh node.");
                var mesh = p["m_Mesh"];
                var guid = mesh["guid"].Scalar;
                var (model, ids) = Model(guid);
                var local = Integer(mesh["fileID"]);
                var geometry = model.Meshes.Values.SingleOrDefault(m => ids.Mesh(m.Name) == local) ??
                    throw new InvalidDataException("No FBX mesh matches the prefab fileID.");
                var skin = model.Nodes.First(n => n.MeshId == geometry.Id).Deformation ??
                    throw new InvalidDataException("Expected FBX deformation.");
                node.MeshId = guid + "-" + mesh["fileID"].Scalar;
                if (!scene.Meshes.ContainsKey(node.MeshId))
                    scene.AddMesh(node.MeshId, geometry.Vertices, geometry.Triangles, geometry.Normals, geometry.Tangents,
                        geometry.Colors, geometry.UV0, geometry.SubMeshIndexCounts,
                        Enumerable.Range(1, 7).Where(i => geometry.GetUVs(i).Count > 0).ToDictionary(i => i, geometry.GetUVs),
                        geometry.QuadSubMeshes, geometry.IsReadable, geometry.Uses32BitIndices, geometry.Name);
                var slots = p["m_Materials"].Items.Select(Material).ToArray();
                if (slots.Length == 0) throw new NotSupportedException("Expected at least one material.");
                int count = geometry.SubMeshIndexCounts.Count;
                if (slots.Length != count)
                {
                    const string type = "PPtr<Material>";
                    node.AddSnapshot(new ObjectSnapshot("Renderer.materials", "SkinnedMeshRenderer",
                        [SnapshotField.Group("m_Materials", "vector",
                            slots.Select(id => SnapshotField.Reference("data", type, id)), type)]));
                }
                node.SetMaterials(Enumerable.Range(0, count).Select(i => slots[Math.Min(i, slots.Length - 1)]));
                node.RendererEnabled = Integer(p["m_Enabled"]) != 0;
                var bones = p["m_Bones"].Items.Select(ptr => Integer(ptr["fileID"]) == 0 ? "" : Transform(ptr)).ToArray();
                if (bones.Length != skin.Bones.Count) throw new InvalidDataException("Bone palette size mismatch.");
                var weights = p["m_BlendShapeWeights"].Items.Select(w => float.Parse(w.Scalar, CultureInfo.InvariantCulture)).ToArray();
                var channels = skin.Frames.GroupBy(f => (f.Name, f.NameOccurrence)).ToArray();
                if (weights.Length > channels.Length) throw new InvalidDataException("Too many blend shape weights.");
                var frames = channels.SelectMany((group, i) => group.Select(f => i >= weights.Length ? f :
                    new SceneBlendFrame(f.Name, f.NameOccurrence, f.FrameWeight, f.DeltaVertices, f.DeltaNormals,
                        f.DeltaTangents, weights[i])));
                var bounds = p["m_AABB"];
                var settings = new SceneSkinnedRenderer(skin.Renderer?.MeshBounds ?? skin.StaticMeshBounds ??
                    throw new InvalidDataException("Missing mesh bounds."),
                    new(Vector(bounds["m_Center"]), Vector(bounds["m_Extent"])), Integer(p["m_UpdateWhenOffscreen"]) != 0,
                    Integer(p["m_SkinnedMotionVectors"]) != 0, (SceneSkinQuality)Integer(p["m_Quality"]));
                node.SetDeformation(skin.Bones.Select((b, i) => new SceneBone(bones[i], b.BindPose)), skin.Influences,
                    frames, Integer(p["m_RootBone"]["fileID"]) == 0 ? null : Transform(p["m_RootBone"]), settings);
            }
        }
        if (scene.Meshes.Count == 0) throw new InvalidDataException("Expected skinned meshes.");
        if (includePlayback)
            scripts = new AvatarPlayback(assets, files, Resolve, Texture, Material)
            {
                YamlCache = yaml, ModelSource = Model, MissingMotion = onUnresolvedMotion
            }.Import(source, scene);
        shaderCompiler?.Build();
        scene.Validate();
        return new(scene, scripts);
    }

    static ObjectSnapshot Descriptor(ComponentValue p, SceneDocument source, Func<ComponentValue, string> transform)
    {
        SnapshotField Coordinates(string key, string type, string axes) => SnapshotField.Group(key, type,
            axes.Select(a => SnapshotField.Scalar(a.ToString(), "float", Float(p[key], a.ToString()))));
        long face = Integer(p["VisemeSkinnedMesh"]["fileID"]);
        var fields = new List<SnapshotField>
        {
            Coordinates("ViewPosition", "Vector3", "xyz"),
            SnapshotField.Scalar("lipSync", "Enum", Integer(p["lipSync"])),
            SnapshotField.Reference("VisemeSkinnedMesh", "PPtr<$SkinnedMeshRenderer>", face == 0 ? "" :
                source.Nodes.Single(n => n.Components.Any(c => c.ClassId == 137 && c.FileId == face)).Id)
        };
        if (p.Values("VisemeBlendShapes").SingleOrDefault() is { } shapes)
            fields.Add(SnapshotField.Group("VisemeBlendShapes", "vector",
                shapes.Items.Select(v => SnapshotField.Scalar("data", "string", v.Scalar)), "string"));
        if (p.Values("MouthOpenBlendShapeName").SingleOrDefault() is { } mouth)
            fields.Add(SnapshotField.Scalar("MouthOpenBlendShapeName", "string", mouth.Scalar));
        if (p.Values("lipSyncJawBone").SingleOrDefault() is { } jaw && Integer(jaw["fileID"]) != 0)
            fields.Add(SnapshotField.Reference("lipSyncJawBone", "PPtr<$Transform>", transform(jaw)));
        foreach (string key in new[] { "lipSyncJawClosed", "lipSyncJawOpen" })
            if (p.Values(key).Any()) fields.Add(Coordinates(key, "Quaternion", "xyzw"));
        return new ObjectSnapshot("AvatarDescriptor", "VRCAvatarDescriptor", fields);
    }

    static long Integer(ComponentValue value) => long.Parse(value.Scalar, CultureInfo.InvariantCulture);
    static float Float(ComponentValue value, string key) => float.Parse(value[key].Scalar, CultureInfo.InvariantCulture);
    static Vector3 Vector(ComponentValue v) => new(Float(v, "x"), Float(v, "y"), Float(v, "z"));

    static void AddImage(SceneDocument scene, string id, string path, bool importer)
    {
        using var file = File.OpenRead(path);
        var image = ImageResult.FromStream(file, ColorComponents.RedGreenBlueAlpha);
        // SceneTexture rows start at the bottom. Average source regions so non-power-of-two
        // images keep their full extent and thin features survive reduction.
        double scale = Math.Min(1, 1024.0 / Math.Max(image.Width, image.Height));
        int width = Math.Max(1, (int)Math.Round(image.Width * scale));
        int height = Math.Max(1, (int)Math.Round(image.Height * scale));
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            int top = y * image.Height / height, bottom = (y + 1) * image.Height / height;
            for (int x = 0; x < width; x++)
            {
                int left = x * image.Width / width, right = (x + 1) * image.Width / width;
                int count = (right - left) * (bottom - top);
                int offset = ((height - 1 - y) * width + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    long sum = 0;
                    for (int row = top; row < bottom; row++)
                        for (int col = left; col < right; col++)
                            sum += image.Data[(row * image.Width + col) * 4 + c];
                    pixels[offset + c] = (byte)((sum + count / 2) / count);
                }
            }
        }
        string name = Path.GetFileNameWithoutExtension(path);
        if (!importer)
        {
            scene.AddTexture(id, name, width, height, pixels);
            return;
        }
        var settings = new Dictionary<string, string>();
        foreach (string line in File.ReadLines(path + ".meta"))
        {
            int split = line.IndexOf(':');
            if (split > 0) settings.TryAdd(line[..split].Trim(), line[(split + 1)..].Trim());
        }
        int Setting(string key, int fallback, int max) =>
            int.TryParse(settings.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out int n) && n >= 0 && n <= max ? n : fallback;
        bool linear = Setting("sRGBTexture", 1, 1) == 0 || Setting("textureType", 0, 100) == 1;
        float bias = float.TryParse(settings.GetValueOrDefault("mipBias"), NumberStyles.Float,
            CultureInfo.InvariantCulture, out float b) && Math.Abs(b) <= 16 ? b : 0;
        int levels = 1;
        if (Setting("enableMipMap", 0, 1) == 1)
        {
            int size = pixels.Length;
            for (int w = width, h = height; w > 1 || h > 1; levels++)
            {
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
                size += w * h * 4;
            }
            Array.Resize(ref pixels, size);
            int start = 0, next = width * height * 4;
            int sw = width, sh = height;
            for (int level = 1; level < levels; level++)
            {
                int w = Math.Max(1, sw / 2), h = Math.Max(1, sh / 2);
                int offset = next;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        for (int c = 0; c < 4; c++)
                        {
                            int sum = 0, count = 0;
                            for (int j = y * sh / h; j < (y + 1) * sh / h; j++)
                                for (int i = x * sw / w; i < (x + 1) * sw / w; i++)
                                {
                                    sum += pixels[start + (j * sw + i) * 4 + c];
                                    count++;
                                }
                            pixels[next++] = (byte)((sum + count / 2) / count);
                        }
                (start, sw, sh) = (offset, w, h);
            }
        }
        scene.AddTexture(id, name, width, height, pixels, levels, linear,
            (TextureWrap)Setting("wrapU", 0, 3), (TextureWrap)Setting("wrapV", 0, 3),
            (TextureFilter)Setting("filterMode", 1, 2), Setting("aniso", 1, 16), bias);
    }
}
