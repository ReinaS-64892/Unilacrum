// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using static Unilacrum.Prefabs.UfbxNative;

namespace Unilacrum.Prefabs;

/// <summary>Optional, explicitly selected FBX and Wavefront OBJ backend. Native scene memory never leaves Import.</summary>
public sealed class UfbxBackend : IModelImportBackend
{
    public string Name => "ufbx";
    public IReadOnlyCollection<string> Extensions { get; } = Array.AsReadOnly(new[] { ".fbx", ".obj" });

    public SceneDocument Import(string file) => Import(file, geometryOnly: false);

    /// <summary>Resolve mesh subassets, their deformation and source hierarchy.
    /// The returned scene uses one neutral material to preserve submesh slots.
    /// Materials, clips and avatar bindings must come from the consuming prefab.</summary>
    public SceneDocument ImportMeshSource(string file) => Import(file, geometryOnly: true);

    // Quaternion signs are observable when a prefab overrides individual
    // m_LocalRotation components. Use the nonnegative-trace branch of matrix
    // conversion, otherwise the largest diagonal, in the converted axes.
    // Keep the original components to avoid another round of TRS rounding.
    internal static Quaternion SerializedRotation(Quaternion rotation)
    {
        float x = MathF.Abs(rotation.X), y = MathF.Abs(rotation.Y), z = MathF.Abs(rotation.Z);
        float pivot = MathF.Abs(rotation.W) >= .5f ? rotation.W
            : x >= y && x >= z ? rotation.X : y >= z ? rotation.Y : rotation.Z;
        return pivot < 0 ? -rotation : rotation;
    }

    static SceneDocument Import(string file, bool geometryOnly)
    {
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension is not (".fbx" or ".obj")) throw new ArgumentException("Expected .fbx or .obj.");
        var options = FbxModel.ImportSettings(file, readModelExtras: true, geometryOnly: geometryOnly);
        var bytes = File.ReadAllBytes(file);
        var error = new byte[1024];
        IntPtr handle;
        try
        {
            handle = extension == ".obj" ? ul_load_obj(bytes, (nuint)bytes.Length, error, (nuint)error.Length)
                : options.Animation is { Enabled: true, CustomProperties: true }
                ? ul_load_custom(bytes, (nuint)bytes.Length, error, (nuint)error.Length)
                : ul_load(bytes, (nuint)bytes.Length, error, (nuint)error.Length);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new NotSupportedException("Build native/ufbx/build.sh and add native/ufbx/bin to LD_LIBRARY_PATH.", e);
        }
        if (handle == IntPtr.Zero)
            throw new InvalidDataException(Encoding.UTF8.GetString(error).TrimEnd('\0'));
        try { return new Projection(handle, file, options).Read(geometryOnly); }
        catch (EntryPointNotFoundException e)
        {
            throw new NotSupportedException("Rebuild the ufbx bridge with native/ufbx/build.sh and check LD_LIBRARY_PATH.", e);
        }
        finally { ul_free(handle); }
    }

    private sealed record Node(int Index, string Name, int Parent, int Mesh, int Slots, bool Synthetic, float[] Trs);

    private sealed class Projection
    {
        readonly IntPtr scene;
        readonly string name;
        readonly FbxAxes axes;
        readonly float scale;
        readonly int maxBones = 4;
        readonly int[]? skeleton;
        readonly float minWeight = .001f;
        readonly bool sort, preserve, normals, tangents, mikk, weld, swapUVs, calculateNormals;
        readonly string normalMode, smoothingSource, materialMode;
        readonly float smoothingCosine;
        readonly bool readable, wide;
        readonly bool addColliders, importVisibility, importShapes, importShapeWeights, legacyShapeNormals;
        readonly string? shapeMode;
        readonly FbxModel.RigSettings? avatar;
        readonly FbxModel.AnimationSettings animation;
        readonly SceneDocument result = new();
        readonly Dictionary<int, Geometry> meshes = new();
        readonly Dictionary<string, string> rendererTargets = new();

        string RendererId(int index) => rendererTargets.GetValueOrDefault(Id(index), Id(index));
        readonly Dictionary<int, string> materials = new();
        readonly Yaml.YamlMapping? meshSettings;
        readonly Node[] nodes;
        readonly ILookup<int, int> byParent;
        readonly Dictionary<int, SceneLight> lights = new();
        readonly Dictionary<int, SceneCamera> cameras = new();
        readonly HashSet<int> aimed = new();
        readonly Dictionary<int, (int Mode, float Distance)> lenses = new();
        readonly Dictionary<string, FbxModel.MaterialLink> links;

        static string Id(int index) => $"node-{index}";
        static string Text(IntPtr str) => Marshal.PtrToStringUTF8(str) ?? throw new InvalidDataException("Missing FBX name.");

        public Projection(IntPtr scene, string file, FbxModel.ModelSettings options)
        {
            this.scene = scene;
            name = Path.GetFileNameWithoutExtension(file);
            var (settings, basis, importAnimation, remaps, rig, mode, readAccess, weights) = options;
            importShapeWeights = weights;
            readable = readAccess;
            wide = FbxModel.GetSetting(settings, "indexFormat") == "2";
            meshSettings = settings;
            materialMode = mode;
            avatar = rig;
            links = remaps;
            animation = importAnimation;
            string? Setting(string key) => FbxModel.GetSetting(settings, key);
            axes = new FbxAxes(ul_setting(scene, 2), ul_setting(scene, 1), ul_setting(scene, 3),
                Setting("bakeAxisConversion") == "1");
            scale = float.Parse(Setting("globalScale") ?? "1", CultureInfo.InvariantCulture);
            if (Setting("useFileScale") != "0") scale *= (float)ul_setting(scene, 0);
            if (!(scale > 0) || !float.IsFinite(scale)) throw new InvalidDataException("Invalid FBX scale.");
            if (Setting("skinWeightsMode") == "1")
            {
                if (!int.TryParse(Setting("maxBonesPerVertex") ?? "4", NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out maxBones) || maxBones is < 1 or > 255 ||
                    !float.TryParse(Setting("minBoneWeight") ?? "0.001", NumberStyles.Float,
                        CultureInfo.InvariantCulture, out minWeight) || !(minWeight >= 0 && minWeight <= 1))
                    throw new InvalidDataException("Invalid custom FBX skin weight settings.");
                // The Editor also drops secondary weights below .001 when the custom minimum is zero.
                minWeight = Math.Max(.001f, minWeight);
            }
            swapUVs = Setting("swapUVChannels") == "1";
            weld = Setting("weldVertices") != "0";
            sort = Setting("sortHierarchyByName") != "0";
            // OBJ groups are children even when the file has only one group.
            bool obj = Path.GetExtension(file).Equals(".obj", StringComparison.OrdinalIgnoreCase);
            preserve = obj || Setting("preserveHierarchy") == "1";
            normals = FbxModel.GetSetting(basis, "normalImportMode") != "2";
            addColliders = Setting("addColliders") == "1";
            importVisibility = Setting("importVisibility") != "0";
            importShapes = Setting("importBlendShapes") != "0";
            shapeMode = FbxModel.GetSetting(basis, "blendShapeNormalImportMode");
            legacyShapeNormals = FbxModel.GetSetting(basis,
                "legacyComputeAllNormalsFromSmoothingGroupsWhenMeshHasBlendShapes") == "1";
            calculateNormals = FbxModel.GetSetting(basis, "normalImportMode") == "1";
            normalMode = FbxModel.GetSetting(basis, "normalCalculationMode") ?? "4";
            smoothingSource = FbxModel.GetSetting(basis, "normalSmoothingSource") ?? "0";
            float smoothingAngle = float.Parse(FbxModel.GetSetting(basis, "normalSmoothAngle") ?? "60", CultureInfo.InvariantCulture);
            if (!(smoothingAngle >= 0 && smoothingAngle <= 180)) throw new InvalidDataException("Invalid FBX smoothing angle.");
            smoothingCosine = MathF.Cos(smoothingAngle * (MathF.PI / 180));
            string tangentMode = FbxModel.GetSetting(basis, "tangentImportMode") ?? "3";
            tangents = normals && tangentMode != "2";
            mikk = tangents && tangentMode == "3";
            bool importCameras = Setting("importCameras") != "0" && ul_count(scene, 4) > 0;
            bool physical = Setting("importPhysicalCameras") != "0";
            bool importLights = Setting("importLights") != "0" && ul_count(scene, 5) > 0;
            nodes = new Node[ul_count(scene, 0)];
            for (int i = 0; i < nodes.Length; i++)
            {
                var info = new int[4];
                var trs = new float[10];
                string label = Text(ul_node(scene, i, info, trs));
                if (obj && info[1] >= 0 && label.Length == 0) label = "default";
                if (importCameras && ReadCamera(i, physical) is { } camera) cameras.Add(i, camera);
                if (importLights)
                {
                    var values = new float[7];
                    int type = ul_light(scene, i, values);
                    if (type != 0)
                    {
                        var kind = type switch
                        {
                            1 => SceneLightKind.Point,
                            2 or 5 => SceneLightKind.Directional,
                            3 => SceneLightKind.Spot,
                            4 => SceneLightKind.Rectangle,
                            _ => throw new NotSupportedException("Unknown FBX light type.")
                        };
                        // Missing OuterAngle yields 45 in the bridge. Non-positive values retain the default.
                        float angle = values[5] <= 0 ? 30 : Math.Clamp(values[5], 1, 179);
                        lights.Add(i, new SceneLight(kind, new Vector3(values[0], values[1], values[2]),
                            Math.Max(0, values[3]), values[4] > 0 ? values[4] * scale : 10, angle, values[6] != 0));
                    }
                }
                nodes[i] = new Node(i, label, info[0], info[1], info[2], info[3] != 0, trs);
            }
            ul_prepare_animation(scene);
            if (Setting("optimizeBones") == "0")
            {
                var declarations = new int[nodes.Length];
                if (ul_skeleton_order(scene, nodes.Length, declarations) == 0)
                    throw new InvalidDataException("Invalid FBX skeleton.");
                skeleton = Enumerable.Range(0, nodes.Length).Where(i => declarations[i] >= 0)
                    .OrderBy(i => declarations[i]).ToArray();
            }
            var order = new int[nodes.Length];
            if (ul_sibling_order(scene, nodes.Length, order) == 0)
                throw new InvalidDataException("Invalid FBX sibling order.");
            byParent = nodes.OrderBy(n => order[n.Index]).ToLookup(n => n.Parent, n => n.Index);
            var names = FbxNodeNames.Resolve(nodes.Single(n => n.Synthetic).Index, i => nodes[i].Name,
                i => byParent[i], Setting("nodeNameCollisionStrategy") == "0");
            foreach (var (index, label) in names)
                nodes[index] = nodes[index] with { Name = label };
        }

        IEnumerable<Node> Children(int index) => byParent[index].Select(i => nodes[i]);

        public SceneDocument Read(bool geometryOnly)
        {
            var synthetic = nodes.Single(n => n.Synthetic);
            var top = Children(synthetic.Index).ToArray();
            var root = !preserve && top.Length == 1 ? top[0] : synthetic;
            var meshNames = FbxNodeNames.MeshNames(root, n => Children(n.Index), n => n.Mesh, n => n.Name);
            var lodNodes = new Dictionary<int, SceneNode>();
            var visibility = new int[nodes.Length];
            var queue = new Queue<Node>();
            queue.Enqueue(root);
            while (queue.TryDequeue(out var n))
            {
                int parentVisible = n == root ? 1 : visibility[n.Parent];
                visibility[n.Index] = importVisibility ? ul_visible(scene, n.Index, parentVisible) : 1;
                if (visibility[n.Index] < 0) throw new InvalidDataException("Invalid FBX visibility node.");
                var item = result.AddNode(Id(n.Index), n == root ? name : n.Name, n == root ? null : Id(n.Parent));
                var local = Local(n, synthetic, n.Trs);
                item.Light = lights.GetValueOrDefault(n.Index);
                item.Camera = cameras.GetValueOrDefault(n.Index);
                if (item.Camera != null)
                {
                    int target = ul_camera_target(scene, n.Index, out int up, out float roll);
                    if (target >= 0)
                    {
                        aimed.Add(n.Index);
                        item.LookAt = new SceneLookAt(Id(target), up >= 0 ? Id(up) : "", roll);
                    }
                }
                item.LocalPosition = local.Position;
                item.LocalRotation = SerializedRotation(local.Rotation);
                item.LocalScale = local.Scale;
                if (n.Mesh >= 0)
                {
                    if (!meshes.TryGetValue(n.Mesh, out var geometry))
                        meshes.Add(n.Mesh, geometry = ReadGeometry(n.Mesh, meshNames[n.Mesh]));
                    item.MeshId = geometry.Mesh.Id;
                    if (item.Name.Contains("_LOD", StringComparison.Ordinal)) lodNodes.Add(n.Index, item);
                    if (geometryOnly)
                    {
                        const string unbound = "unbound";
                        if (!result.Materials.ContainsKey(unbound)) result.AddMaterial(unbound, Vector3.One);
                        item.SetMaterials(geometry.Slots.Select(_ => unbound));
                    }
                    else item.SetMaterials(geometry.Slots.Select(slot => Material(n, slot)));
                    item.MeshCollider = addColliders && geometry.Skin == null;
                    if (geometry.Skin != null || geometry.Channels.Count > 0)
                        Deform(item, n, geometry);
                    else
                    {
                        item.RendererEnabled = visibility[n.Index] != 0;
                    }
                }
                var ordered = Children(n.Index);
                if (sort) ordered = ordered.OrderBy(c => c.Name, FbxNodeNames.Order);
                foreach (var child in ordered) queue.Enqueue(child);
            }
            if (animation.Legacy && animation.LegacyGeneration is 1 or 2 or 3)
            {
                // Only a single skin moves to its skeleton root. Count instances,
                // not distinct meshes or skeletons. Clips stay on the source node.
                var skins = result.Nodes.Where(n => n.Deformation?.RootBoneId != null).Take(2).ToArray();
                if (skins.Length == 1)
                {
                    var source = skins[0];
                    var deformation = source.Deformation!;
                    var target = result.Nodes.Single(n => n.Id == deformation.RootBoneId);
                    if (target.Deformation == null)
                    {
                        target.RetainedMeshFilterId = target.MeshId;
                        target.MeshId = source.MeshId;
                        target.SetMaterials(source.MaterialIds);
                        target.RendererEnabled = source.RendererEnabled;
                        target.SetDeformation(deformation.Bones, deformation.Influences, deformation.Frames, null, deformation.Renderer);
                        source.SetDeformation([], [], []);
                        source.MeshId = "";
                        source.SetMaterials([]);
                        rendererTargets.Add(source.Id, target.Id);
                        foreach (int key in lodNodes.Keys.Where(k => lodNodes[k] == source).ToArray())
                            lodNodes[key] = target;
                    }
                }
            }
            if (geometryOnly)
            {
                result.Validate();
                return result;
            }
            if (animation.Constraints) ReadConstraints();
            FbxModel.ImportLods(result, meshSettings, root.Index, i => byParent[i], lodNodes);
            avatar?.Apply(result);
            if (animation.Enabled || animation.Legacy) ReadAnimations(synthetic, root);
            result.Validate();
            return result;
        }

        string Material(Node n, int slot)
        {
            int index = -1;
            if (materialMode != "0" && n.Slots > 0)
            {
                index = ul_slot(scene, n.Index, slot);
                if (index < 0) throw new InvalidDataException("Invalid material slot.");
            }
            if (materials.TryGetValue(index, out var previous)) return previous;
            var color = Vector3.One;
            float opacity = 1;
            bool forceTransparent = false;
            Vector4? emission = null;
            SceneEmissionMode? emissionMode = null;
            float? smoothness = null, normalScale = null;
            var bindings = new List<SceneTextureBinding>();
            if (index >= 0)
            {
                if (links.TryGetValue(Text(ul_material_name(scene, index)), out var link))
                {
                    var external = result.AddExternalMaterial($"material-{index}", link.Guid, link.FileId, link.Type);
                    materials.Add(index, external.Id);
                    return external.Id;
                }
                var rgba = new float[8];
                int colors = ul_material_colors(scene, index, materialMode == "1" ? 1 : 0, rgba);
                if (colors == 0) throw new InvalidDataException("Invalid FBX material.");
                if (colors >= 2) emission = new Vector4(rgba[4], rgba[5], rgba[6], rgba[7]);
                opacity = rgba[3];
                int count = ul_texture_count(scene, index);
                if (count < 0) throw new InvalidDataException("Invalid FBX texture count.");
                for (int i = 0; i < count; i++)
                {
                    var m = new float[10];
                    int texture = ul_texture_transforms(scene, index, i, out var property, out var file,
                        out var uv, out var flags, m);
                    if (texture == -2) continue; // Empty layer or superseded by a direct file.
                    if (texture < 0) throw new NotSupportedException("Expected a file texture.");
                    // Standard takes the first connection per FBX property in both import modes.
                    string propertyName = Text(property);
                    // Standard uses this connection to select blending without sampling its image.
                    if (propertyName == "TransparentColor")
                    {
                        forceTransparent = true;
                        continue;
                    }
                    if (propertyName is "SpecularColor" or "SpecularFactor" or "Shininess" or "ShininessExponent" or
                        "ReflectionColor" or "ReflectionFactor" or "TransparencyFactor" or "Opacity" or
                        "AmbientColor" or "AmbientFactor" or "DiffuseFactor" or "EmissiveFactor" or
                        "DisplacementColor" or "VectorDisplacementColor") continue;
                    if (propertyName is "DiffuseColor" or "EmissiveColor" or "NormalMap" or "Bump" &&
                        bindings.Any(binding => binding.Property == propertyName)) continue;
                    string path = Marshal.PtrToStringUTF8(file) ?? "";
                    string name = Path.GetFileName(path.Replace('\\', '/'));
                    bindings.Add(new SceneTextureBinding($"texture-{texture}", propertyName, name,
                        Marshal.PtrToStringUTF8(uv) ?? "", new Matrix3x2(m[0], m[1], m[2], m[3], m[4], m[5]),
                        new Vector4(m[6], m[7], m[8], m[9]), (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0));
                }
                // Legacy keeps the diffuse tint and bakes mapped emission.
                color = materialMode != "1" && bindings.Any(b => b.Property == "DiffuseColor")
                    ? Vector3.One : new Vector3(rgba[0], rgba[1], rgba[2]);
                if (bindings.Any(b => b.Property == "EmissiveColor"))
                {
                    emission = Vector4.One;
                    emissionMode = materialMode == "1" ? SceneEmissionMode.Baked :
                        colors == 3 ? SceneEmissionMode.Disabled : SceneEmissionMode.Realtime;
                }
                int phong = ul_material_surface(scene, index, out float shininess, out float bump);
                if (phong < 0) throw new InvalidDataException("Invalid FBX material.");
                if (bindings.Any(b => b.IsNormalMap))
                {
                    // Both properties target one Standard shader slot. The preferred
                    // FBX connection depends on the material import mode.
                    bool legacy = materialMode == "1";
                    string preferred = legacy ? "NormalMap" : "Bump";
                    if (bindings.Any(b => b.Property == preferred))
                        bindings.RemoveAll(b => b.IsNormalMap && b.Property != preferred);
                    normalScale = legacy ? 1 : bump;
                }
                if (forceTransparent || phong != 0 || emission.HasValue || opacity < 1 || bindings.Count != 0)
                    smoothness = materialMode == "1" ? 0 : MathF.Sqrt(shininess / 100f);
            }
            string key = $"material-{index}";
            string id = smoothness.HasValue
                ? result.AddStandardMaterial(key, color, smoothness.Value, forceTransparent, bindings, opacity,
                    emission, emissionMode, normalScale).Id
                : result.AddHdrMaterial(key, color, bindings, opacity).Id;
            materials.Add(index, id);
            return id;
        }

        readonly List<(int Index, SceneNode Owner, int Slot)> constraintBindings = new();

        float ConstraintValue(AnimatedProperty property, ConstraintKind kind, float[] values)
        {
            float v = values[0];
            if (property <= AnimatedProperty.ConstraintSourceWeight) return v * .01f;
            if (property <= AnimatedProperty.TranslationOffsetZ)
                return property == AnimatedProperty.TranslationOffsetX ? -v * scale : v * scale;
            if (property > AnimatedProperty.RotationOffsetZ) return v;

            // Only animated parent offsets use radians. Unity folds X into [-90,90]
            // and adjusts the other two angles to keep the same orientation.
            double unit = kind == ConstraintKind.Parent ? 1 : Math.PI / 180;
            double x = values[1] * unit;
            if (property == AnimatedProperty.RotationOffsetX)
                return (float)(Math.Asin(Math.Sin(x)) * (180 / Math.PI));
            double angle = -v * unit + (Math.Cos(x) < 0 ? Math.PI : 0);
            return (float)(Math.IEEERemainder(angle, 2 * Math.PI) * (180 / Math.PI));
        }

        void ReadConstraints()
        {
            int count = ul_count(scene, 7);
            if (count <= 0) return;
            var objects = result.Nodes.ToDictionary(n => n.Id);
            var groups = new Dictionary<SceneNode, List<SceneConstraint>>();
            var info = new int[6];
            var values = new float[13];
            var sourceValues = new float[7];
            for (int i = 0; i < count; i++)
            {
                int type = ul_transform_constraint(scene, i, info, values);
                if (type == 0) continue;
                if (type < 0 || info[1] < 0 || !objects.TryGetValue(Id(info[0]), out var owner))
                    throw new InvalidDataException("Invalid FBX constraint.");
                var kind = (ConstraintKind)type;
                var sources = new (string, float)[info[1]];
                var offsets = kind == ConstraintKind.Parent ? new (Vector3, Vector3)[sources.Length] : null;
                for (int j = 0; j < sources.Length; j++)
                {
                    int source = ul_transform_source(scene, i, j, sourceValues);
                    if (source < 0) throw new InvalidDataException("Invalid FBX constraint source.");
                    sources[j] = (Id(source), sourceValues[0]);
                    if (offsets != null)
                        offsets[j] = (new Vector3(-sourceValues[1], sourceValues[2], sourceValues[3]) * scale,
                            new Vector3(sourceValues[4], -sourceValues[5], -sourceValues[6]));
                }
                var parent = offsets == null ? null : new ParentSettings((ConstraintAxes)info[4],
                    RestAngles(owner.LocalRotation), offsets);
                var aim = kind != ConstraintKind.Aim ? null : new AimSettings(
                    new Vector3(-values[4], values[5], values[6]), new Vector3(values[7], values[8], values[9]),
                    new Vector3(values[10], values[11], values[12]), (ConstraintWorldUp)info[4],
                    info[5] < 0 ? "" : Id(info[5]));
                var (rest, offset) = kind switch
                {
                    ConstraintKind.Position => (owner.LocalPosition, new Vector3(-values[1], values[2], values[3]) * scale),
                    ConstraintKind.Parent => (owner.LocalPosition, Vector3.Zero),
                    ConstraintKind.Rotation or ConstraintKind.Aim => (RestAngles(owner.LocalRotation), new Vector3(values[1], -values[2], -values[3])),
                    ConstraintKind.Scale => (owner.LocalScale, new Vector3(values[1], values[2], values[3])),
                    _ => throw new InvalidDataException("Unknown FBX constraint kind.")
                };
                if (!groups.TryGetValue(owner, out var list)) groups.Add(owner, list = new());
                constraintBindings.Add((i, owner, list.Count));
                list.Add(new SceneConstraint(kind, (ConstraintAxes)info[2], info[3] != 0, values[0], rest, offset, sources, parent, aim));
            }
            foreach (var (node, constraints) in groups) node.SetConstraints(constraints);
        }

        // Unity stores the rest orientation as signed Z-X-Y Euler angles.
        static Vector3 RestAngles(Quaternion rotation)
        {
            var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
            float x = MathF.Asin(Math.Clamp(-m.M32, -1, 1));
            var angles = MathF.Abs(m.M32) < .999999f
                ? new Vector3(x, MathF.Atan2(m.M31, m.M33), MathF.Atan2(m.M12, m.M22))
                : new Vector3(x, MathF.Atan2(-m.M13, m.M11), 0);
            return angles * (180 / MathF.PI);
        }

        SceneCamera? ReadCamera(int index, bool physical)
        {
            var v = new float[14];
            int status = ul_camera(scene, index, v);
            if (status < 0) throw new InvalidDataException("Invalid camera node.");
            if (status == 0) return null;
            var sensor = new Vector2(v[2], v[3]) * 25.4f;
            var shift = new Vector2(v[4] / v[2], v[5] / v[3]);
            // Unity stores vertical FOV. HorizontalAndVertical imports at the minimum FOV.
            float vertical = v[10] switch
            {
                0 => .00001f,
                1 => (float)(360 / Math.PI * Math.Atan(Math.Tan(v[7] * Math.PI / 360) * v[3] / v[2])),
                2 => v[7],
                3 => v[6] == 0 ? 0 : (float)(360 / Math.PI * Math.Atan(sensor.Y / (2 * v[6]))),
                _ => throw new NotSupportedException("Unsupported FBX camera aperture mode.")
            };
            // Half the frustum height at the FBX interest point, also stored for perspective cameras.
            float size = v[13] == 0 ? 5 : v[10] == 0 ? 0 :
                v[13] * scale * MathF.Tan(vertical * (MathF.PI / 360));
            bool usePhysical = physical && v[10] == 3 && v[12] != 0;
            lenses.Add(index, ((int)v[10], v[13]));
            bool orthographic = !usePhysical && v[11] == 1;
            // Negative clip distances leave the Camera defaults in place. The
            // minimum spacing and perspective near limit apply in Unity units.
            float near = v[0] < 0 ? .3f : v[0] * scale;
            if (!orthographic) near = Math.Max(.01f, near);
            float far = Math.Max(near + .01f, v[1] < 0 ? 1000 : v[1] * scale);
            float focal = v[6];
            if (usePhysical)
            {
                focal = Math.Max(focal, sensor.Y / (2 * MathF.Tan(179 * MathF.PI / 360)));
                vertical = (float)(360 / Math.PI * Math.Atan(sensor.Y / (2 * focal)));
            }
            return new SceneCamera(orthographic, usePhysical, near, far,
                Math.Clamp(vertical, .00001f, 179), size, focal, sensor, shift, Math.Max(.1f, v[8] * scale),
                (CameraGateFit)v[9]);
        }

        SceneTransformSample Local(Node node, Node synthetic, float[] t)
        {
            var rotation = new Quaternion(t[3], -t[4], -t[5], t[6]);
            if (cameras.ContainsKey(node.Index))
                rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2);
            if (lights.ContainsKey(node.Index))
                rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            var position = new Vector3(-t[0], t[1], t[2]) * scale;
            var scaling = new Vector3(t[7], t[8], t[9]);
            axes.Transform(node.Parent == synthetic.Index, ref position, ref rotation, ref scaling);
            return new SceneTransformSample(position, rotation, scaling);
        }

        readonly record struct Clip(int Stack, string Name, string Take, double Start, double End,
            double Rate, bool LoopTime, SceneAnimationEvent[] Events, AnimatorCurve[] Curves, double TakeStart,
            SceneAnimationMask? Mask = null, RootMotionSettings? RootSettings = null, bool LoopPose = false, float CycleOffset = 0,
            ClipWrap WrapMode = ClipWrap.Default);

        IEnumerable<(Clip Slice, double? Reference, Clip? Preview)> Clips()
        {
            var takes = new Dictionary<string, Clip?>(StringComparer.Ordinal);
            int count = ul_count(scene, 3);
            for (int i = 0; i < count; i++)
            {
                var info = new double[3];
                string name = Text(ul_clip(scene, i, info));
                var clip = new Clip(i, name, "", info[0], info[1], info[2], false, [], [], info[0], WrapMode: animation.WrapMode);
                if (animation.Clips.Count == 0) yield return (clip, null, null);
                else if (!takes.TryAdd(name, clip)) takes[name] = null;
            }

            // The importer list selects and orders slices, including multiple slices of one take.
            foreach (var range in animation.Clips)
            {
                var key = range.Take.Length == 0 && count == 1 ? takes.Keys.Single() : range.Take;
                if (!takes.TryGetValue(key, out var match) || match is not Clip take)
                    throw new InvalidDataException("Missing or ambiguous FBX animation take.");
                // Frames are absolute, including for takes with nonzero local start.
                double start = range.First / take.Rate, end = range.Last / take.Rate;
                // Unity preserves pre-roll, clips the tail, and emits an empty clip
                // for a requested interval entirely outside the take.
                end = end <= take.Start ? start : Math.Max(start, Math.Min(end, take.End));
                // Event time is normalized against the requested slice, even when its tail is clipped.
                double requested = (range.Last - range.First) / take.Rate;
                var events = range.Events.Select(e => e.AtDuration(requested)).ToArray();
                // Custom Animator curves use a minimum span of one frame.
                double span = Math.Max(requested, 1 / take.Rate);
                var curves = range.NormalizedCurves.Select(c => new AnimatorCurve(c.Name,
                    c.Keys.Select(k => new AnimatorKey(k.Time * span, k.Value, (float)(k.InSlope / span),
                        (float)(k.OutSlope / span), k.TangentMode, k.Weights, k.InWeight, k.OutWeight)),
                    c.PreWrap, c.PostWrap)).ToArray();
                var slice = new Clip(take.Stack, range.Name, take.Name, start, end, take.Rate, range.LoopTime, events, curves, take.Start,
                    range.Mask, range.RootSettings, range.LoopPose, range.CycleOffset, range.WrapMode);
                // Unity selects the reference source before clipping the requested tail to the take.
                bool outside = range.AdditiveFrame is double frame && (frame < range.First || frame > range.Last);
                yield return (slice, range.AdditiveFrame, outside ? take : null);
            }
        }

        // Projection curves use the source camera distance (before model scaling).
        // The Editor scales the source tangent by the ratio of converted to original value.
        static PropertyTrack ProjectionTrack(string id, AnimatedProperty property, float[] source,
            SceneCamera camera, (int Mode, float Distance) lens, double duration, double rate, double error)
        {
            int last = source.Length - 1;
            double Time(int i) => i == last ? duration : i / rate;
            var values = new float[source.Length];
            var slopes = new float[source.Length];
            var sensor = camera.SensorSize;
            for (int i = 0; i <= last; i++)
            {
                double x = source[i];
                double tangent = Math.Tan(x * Math.PI / 360);
                double value = camera.Orthographic ? lens.Distance * tangent : lens.Mode switch
                {
                    1 => 360 / Math.PI * Math.Atan(tangent * sensor.Y / sensor.X),
                    2 => x,
                    3 => 360 / Math.PI * Math.Atan(sensor.X * sensor.Y / (25.4 * 2 * x)),
                    _ => throw new NotSupportedException("Unsupported animated camera aperture.")
                };
                int a = Math.Max(0, i - 1), b = Math.Min(last, i + 1);
                double derivative = a == b ? 0 : (source[b] - source[a]) / (Time(b) - Time(a));
                values[i] = (float)value;
                slopes[i] = (float)(x == 0 ? 0 : derivative * value / x);
            }

            double Evaluate(int a, int b, double time)
            {
                double span = Time(b) - Time(a);
                return PropertyTrack.Hermite(values[a], values[b], slopes[a], slopes[b],
                    span, (time - Time(a)) / span);
            }

            bool CanRemove(int first, int end)
            {
                // Compare both the original keys and the curve between them.
                for (int i = first; i < end; i++)
                {
                    double mid = (Time(i) + Time(i + 1)) / 2;
                    double reference = Evaluate(i, i + 1, mid);
                    if (Math.Abs(Evaluate(first, end, mid) - reference) > error * Math.Abs(reference) ||
                        Math.Abs(Evaluate(first, end, Time(i)) - values[i]) > error * Math.Abs(values[i]))
                        return false;
                }
                return true;
            }

            var frames = new List<int> { 0 };
            for (int first = 0; first < last;)
            {
                int end = first + 1;
                // Limit candidate spans so long, nearly constant takes have bounded work.
                while (error > 0 && end < last && end - first < 128 && CanRemove(first, end + 1)) end++;
                frames.Add(end);
                first = end;
            }
            return new PropertyTrack(id, property, frames.Select(i => values[i]), frames, frames.Select(i => slopes[i]));
        }

        Node? FindMotionNode(Node root)
        {
            if (animation.MotionNode.Length == 0) return null;
            Node? current = root;
            foreach (var name in animation.MotionNode.Split('/'))
            {
                current = Children(current.Index).FirstOrDefault(n => n.Name == name);
                if (current == null) return null;
            }
            return current;
        }

        TransformTrack ReadMotion(Clip clip, Node root, Node synthetic, Node source, bool isRoot,
            int count, ref long remaining)
        {
            remaining -= (long)count * 40;
            if (remaining < 0) throw new InvalidDataException("Animation samples exceed 16 MiB.");
            var buffer = new float[10];
            // Collapse runs of static ancestors once, avoiding depth × frame-count work on long rigs.
            var path = new List<(Node? Animated, Matrix4x4 Matrix, Quaternion Rotation)>();
            for (var node = source; ; node = nodes[node.Parent])
            {
                int keyed = node.Synthetic ? 0 : ul_sample_v4(scene, clip.Stack, node.Index, -1, -1, clip.Start, null);
                if (keyed < 0) throw new InvalidDataException("Invalid motion source.");
                if (keyed != 0) path.Add((node, Matrix4x4.Identity, Quaternion.Identity));
                else
                {
                    var local = Local(node, synthetic, node.Trs);
                    var matrix = Matrix4x4.CreateScale(local.Scale) * Matrix4x4.CreateFromQuaternion(local.Rotation)
                        * Matrix4x4.CreateTranslation(local.Position);
                    if (path.Count != 0 && path[^1].Animated == null)
                        path[^1] = (null, path[^1].Matrix * matrix, local.Rotation * path[^1].Rotation);
                    else path.Add((null, matrix, local.Rotation));
                }
                if (node == root) break;
            }

            // Compose from the bone upwards, including each ancestor's nonuniform scale.
            SceneTransformSample Evaluate(double time)
            {
                var position = Vector3.Zero;
                var rotation = Quaternion.Identity;
                foreach (var (node, matrix, orientation) in path)
                {
                    if (node == null)
                    {
                        position = Vector3.Transform(position, matrix);
                        rotation = orientation * rotation;
                        continue;
                    }
                    if (ul_sample_v4(scene, clip.Stack, node.Index, -1, -1, time, buffer) != 1)
                        throw new InvalidDataException("Failed to sample motion source.");
                    var local = Local(node, synthetic, buffer);
                    position = local.Position + Vector3.Transform(position * local.Scale, local.Rotation);
                    rotation = local.Rotation * rotation;
                }
                return new SceneTransformSample(position, Quaternion.Normalize(rotation), Vector3.One);
            }

            // RootQ is relative to the take's initial orientation, even for a later slice.
            var inverse = isRoot ? Quaternion.Conjugate(Evaluate(clip.TakeStart).Rotation) : Quaternion.Identity;
            var samples = new SceneTransformSample[count];
            for (int k = 0; k < count; k++)
            {
                var pose = Evaluate(k == count - 1 ? clip.End : Math.Min(clip.End, clip.Start + k / clip.Rate));
                var rotation = pose.Rotation * inverse;
                if (k > 0 && Quaternion.Dot(rotation, samples[k - 1].Rotation) < 0) rotation = -rotation;
                samples[k] = new SceneTransformSample(pose.Position, rotation, Vector3.One);
            }
            return new TransformTrack(Id(source.Index), samples);
        }

        AnimatorCurve CustomCurve(string name, float[] values, double duration, double rate)
        {
            int last = values.Length - 1;
            double Time(int k) => k == last ? duration : k / rate;
            AnimatorKey Key(int k)
            {
                int a = Math.Max(0, k - 1), b = Math.Min(last, k + 1);
                float slope = a == b ? 0 : (float)((values[b] - values[a]) / (Time(b) - Time(a)));
                return new AnimatorKey(Time(k), values[k], slope, slope);
            }
            var frames = Enumerable.Range(0, values.Length);
            if (animation.ReductionError > 0 && last > 1)
            {
                // Keep both neighbours of each bend. Their slopes delimit the
                // Hermite segment without changing the adjacent straight runs.
                var keep = new bool[values.Length];
                keep[0] = keep[last] = true;
                for (int k = 1; k < last; k++)
                {
                    double t = (Time(k) - Time(k - 1)) / (Time(k + 1) - Time(k - 1));
                    double linear = values[k - 1] + t * (values[k + 1] - values[k - 1]);
                    if (Math.Abs(values[k] - linear) > 1e-6 * Math.Max(1, Math.Abs(values[k])))
                        keep[k - 1] = keep[k] = keep[k + 1] = true;
                }
                // Small local errors can accumulate across long spans. Retain a
                // whole span if its reconstructed keys leave the sample tolerance.
                int first = 0;
                for (int end = 1; end <= last; end++)
                {
                    if (!keep[end]) continue;
                    var left = Key(first);
                    var right = Key(end);
                    double span = right.Time - left.Time;
                    for (int k = first + 1; k < end; k++)
                    {
                        double restored = PropertyTrack.Hermite(left.Value, right.Value, left.OutSlope, right.InSlope,
                            span, (Time(k) - left.Time) / span);
                        if (Math.Abs(restored - values[k]) <= 1e-5 * Math.Max(1, Math.Abs(values[k]))) continue;
                        Array.Fill(keep, true, first, end - first);
                        break;
                    }
                    first = end;
                }
                frames = frames.Where(k => keep[k]);
            }
            return new AnimatorCurve(name, frames.Select(Key));
        }

        void ReadAnimations(Node synthetic, Node root)
        {
            var players = new Dictionary<string, List<int>>();
            var rendererBounds = new LegacyClipBounds.SkinBounds();
            string rootId = Id(root.Index);
            bool cull = animation.Legacy && animation.LegacyGeneration != 0 &&
                result.Nodes.Any(n => n.Deformation != null);
            if (animation.Legacy)
            {
                foreach (var n in result.Nodes)
                {
                    if (n.Id != rootId && animation.LegacyGeneration is not (1 or 2)) continue;
                    if (!animation.Enabled || animation.LegacyGeneration == 0)
                        n.LegacyPlayer = new SceneLegacyPlayer([], n.Id == rootId && cull);
                    players.Add(n.Id, []);
                }
                if (animation.LegacyGeneration == 0) return;
            }
            if (!animation.Enabled) return;
            var human = avatar?.Humanoid == null ? null : FbxHumanMotion.Avatar(result);
            FbxHumanMotion? converter = null;
            bool HumanTransform(string id) => human != null && (converter ??= new(result, human)).Requires(id);
            var rootBone = avatar is { Motion.Length: > 0 }
                ? nodes.FirstOrDefault(n => n != root && !n.Synthetic && n.Name == avatar.Motion) : null;
            var motionNode = FindMotionNode(root);
            // Bound aggregate sample storage before allocating arrays for untrusted timelines.
            long remaining = 16 * 1024 * 1024;
            Dictionary<string, SceneNode>? hierarchy = null;
            bool Included(string id, HashSet<string> active)
            {
                hierarchy ??= result.Nodes.ToDictionary(n => n.Id);
                var path = new Stack<string>();
                for (var n = hierarchy[id]; n.ParentId != null; n = hierarchy[n.ParentId])
                    path.Push(n.Name);
                return active.Contains(string.Join("/", path));
            }

            var previews = new Dictionary<int, SceneAnimation>();
            foreach (var (slice, reference, preview) in Clips())
            {
                var animationClip = ReadClip(slice);
                if (animationClip == null) continue;
                if (reference is double frame)
                {
                    SceneAnimation? source = null;
                    if (preview is Clip take && !previews.TryGetValue(take.Stack, out source))
                    {
                        source = ReadClip(take) ?? throw new InvalidDataException("Missing additive source take.");
                        previews.Add(take.Stack, source);
                    }
                    animationClip = animationClip.WithAdditiveReference(frame, source);
                }
                if (!animation.Legacy) result.AddAnimation(animationClip);
                else if (animation.LegacyGeneration == 2) SplitLegacy(animationClip);
                else AddLegacy(rootId, animationClip);
            }
            if (animation.Legacy)
                foreach (var n in result.Nodes)
                    if (players.TryGetValue(n.Id, out var indices))
                        n.LegacyPlayer = new SceneLegacyPlayer(indices, n.Id == rootId && cull);

            rendererBounds.Apply();

            void AddLegacy(string id, SceneAnimation clip)
            {
                players[id].Add(result.Animations.Count);
                result.AddAnimation(clip.WithPlayback(true, clip.WrapMode, LegacyClipBounds.Calculate(result, clip, id, rendererBounds)));
            }

            // Per-object Legacy clips use paths relative to their owning Animation component.
            void SplitLegacy(SceneAnimation clip)
            {
                var transforms = clip.Transforms.ToLookup(t => t.NodeId);
                var owners = rendererTargets.ToDictionary(p => p.Value, p => p.Key);
                string Owner(string id) => owners.GetValueOrDefault(id, id);
                var shapes = clip.BlendShapes.ToLookup(t => Owner(t.NodeId));
                var visibility = clip.Visibility.ToLookup(t => Owner(t.NodeId));
                var properties = clip.Properties.ToLookup(t => t.MaterialSlot >= 0 ? Owner(t.NodeId) : t.NodeId);
                foreach (string id in players.Keys)
                {
                    if (!transforms.Contains(id) && !shapes.Contains(id) && !visibility.Contains(id) &&
                        !properties.Contains(id) && !(id == rootId && clip.AnimatorCurves.Count != 0)) continue;
                    var part = new SceneAnimation(clip.Name, clip.StartTime, clip.Duration, clip.FrameRate,
                        transforms[id], shapes[id], clip.TakeName, clip.LoopTime, visibility[id], properties[id],
                        clip.Events, clip.Mask, id == rootId ? clip.AnimatorCurves : null, null,
                        clip.RootSettings, clip.LoopPose, clip.CycleOffset);
                    AddLegacy(id, part.WithPlayback(true, clip.WrapMode));
                }
            }

            SceneAnimation? ReadClip(Clip clip)
            {
                var active = clip.Mask is { Transforms.Count: > 0 } mask
                    ? mask.Transforms.Where(t => t.Weight > 0).Select(t => t.Path).ToHashSet(StringComparer.Ordinal)
                    : null;
                bool masked = false;
                int i = clip.Stack;
                double start = clip.Start, duration = clip.End - start, rate = clip.Rate;
                bool emptyRange = duration == 0;
                double extraDuration = clip.Events.Length == 0 ? 0 : Math.Max(0, clip.Events.Max(e => e.Time));
                foreach (var curve in clip.Curves)
                    if (curve.Keys.Count != 0) extraDuration = Math.Max(extraDuration, curve.Keys[^1].Time);
                duration = Math.Max(duration, extraDuration);
                int count = SceneAnimation.GetSampleCount(duration, rate);
                var transforms = new List<TransformTrack>();
                var shapes = new List<BlendShapeTrack>();
                var visibility = new List<VisibilityTrack>();
                var properties = new List<PropertyTrack>();
                var custom = new List<AnimatorCurve>();
                var buffer = new float[10];

                T[]? Read<T>(int target, int d, int c, Func<T> value, int source = -1)
                {
                    int Sample(double time, float[]? output) => d == -6
                        ? ul_sample_material(scene, i, target, c, source, time, output)
                        : d == -5
                        ? ul_sample_custom(scene, i, target, c, time, output)
                        : d == -4
                        ? ul_sample_constraint(scene, i, target, source, c, time, output)
                        : ul_sample_v4(scene, i, target, d, c, time, output);
                    int keyed = Sample(start, null);
                    if (keyed == 0) return null;
                    if (keyed < 0) throw new InvalidDataException("Invalid animation target.");
                    if (d == -1 && active != null && !HumanTransform(Id(target)) && !Included(Id(target), active))
                    {
                        masked = true;
                        return null;
                    }
                    remaining -= (long)count * (d is -1 or -5 ? 40 : d == -3 && c >= 15 ? 12 : 4);
                    if (remaining < 0) throw new InvalidDataException("Animation samples exceed 16 MiB.");
                    var samples = new T[count];
                    for (int k = 0; k < count; k++)
                    {
                        double time = k == count - 1 ? clip.End : Math.Min(clip.End, start + k / rate);
                        if (Sample(time, buffer) != 1)
                            throw new InvalidDataException("Failed to evaluate FBX animation.");
                        samples[k] = value();
                    }
                    return samples;
                }

                void MaterialChannels(Node node, int slot, int material)
                {
                    bool legacy = materialMode == "1";
                    int diffuse = ul_material_keys(scene, i, material, 0);
                    int emission = legacy ? 0 : ul_material_keys(scene, i, material, 1);
                    int factor = ul_material_keys(scene, i, material, 2);
                    int transparent = ul_material_keys(scene, i, material, 3);
                    if ((diffuse | emission | factor | transparent) == 0) return;
                    if ((diffuse | emission | factor | transparent) < 0)
                        throw new InvalidDataException("Invalid animated FBX material.");

                    string id = RendererId(node.Index);
                    void Add(AnimatedProperty property, float[] samples)
                    {
                        if (!legacy && property == AnimatedProperty.MaterialAlpha)
                        {
                            // Unity inverts the transparency values but retains the
                            // original transparency slopes on the opacity curve.
                            remaining -= 8L * count;
                            if (remaining < 0) throw new InvalidDataException("Animation samples exceed 16 MiB.");
                            var slopes = new float[count];
                            double Time(int k) => k == count - 1 ? duration : k / rate;
                            for (int k = 0; k < count; k++)
                            {
                                int a = Math.Max(0, k - 1), b = Math.Min(count - 1, k + 1);
                                if (b != a) slopes[k] = (float)((samples[a] - samples[b]) / (Time(b) - Time(a)));
                            }
                            properties.Add(new PropertyTrack(id, property, samples, Enumerable.Range(0, count),
                                slopes, materialSlot: slot));
                        }
                        else properties.Add(new PropertyTrack(id, property, samples, [], [], materialSlot: slot));
                    }

                    bool fill = !legacy && (factor | transparent) != 0;
                    var color = fill ? result.Materials[materials[material]].BaseColor : default;
                    for (int axis = 0; axis < 3; axis++)
                    {
                        if (fill)
                        {
                            remaining -= 4L * count;
                            if (remaining < 0) throw new InvalidDataException("Animation samples exceed 16 MiB.");
                            Add(AnimatedProperty.MaterialRed + axis, Enumerable.Repeat(color[axis], count).ToArray());
                        }
                        else if ((diffuse & (1 << axis)) != 0)
                            Add(AnimatedProperty.MaterialRed + axis, Read(material, -6, 0, () => buffer[0], axis)!);
                        if ((emission & (1 << axis)) != 0)
                            Add(AnimatedProperty.EmissionRed + axis, Read(material, -6, 1, () => buffer[0], axis)!);
                    }
                    if (((factor | transparent) & 1) != 0)
                        Add(AnimatedProperty.MaterialAlpha, Read(material, -6, factor != 0 ? 2 : 3, () => 1 - buffer[0], 0)!);
                }

                foreach (var node in nodes)
                {
                    if (node.Synthetic) continue;
                    if (animation.CustomProperties && !emptyRange)
                    {
                        int cursor = 0;
                        while (true)
                        {
                            var name = ul_next_custom(scene, i, node.Index, ref cursor);
                            if (name == IntPtr.Zero) break;
                            var values = Read(node.Index, -5, cursor - 1, () => buffer[0]);
                            if (values != null) custom.Add(CustomCurve(Text(name), values, duration, rate));
                        }
                    }
                    var track = Read(node.Index, -1, -1, () => Local(node, synthetic, buffer));
                    if (track != null) transforms.Add(new TransformTrack(Id(node.Index), track));
                    void AddChannel(AnimatedProperty property)
                    {
                        var samples = Read(node.Index, -3, (int)property, () => property switch
                        {
                            AnimatedProperty.LightIntensity => buffer[0] * .01f,
                            AnimatedProperty.LightRange or AnimatedProperty.CameraFocusDistance => buffer[0] * scale,
                            AnimatedProperty.CameraSensorWidth or AnimatedProperty.CameraSensorHeight => buffer[0] * 25.4f,
                            AnimatedProperty.CameraShiftX or AnimatedProperty.CameraShiftY => buffer[0] / buffer[1],
                            _ => buffer[0]
                        });
                        if (samples != null) properties.Add(new PropertyTrack(Id(node.Index), property, samples));
                    }
                    if (lights.ContainsKey(node.Index))
                        for (var p = AnimatedProperty.LightIntensity; p <= AnimatedProperty.LightRange; p++) AddChannel(p);
                    if (cameras.TryGetValue(node.Index, out var camera))
                    {
                        if (camera.Physical)
                            for (var p = AnimatedProperty.CameraFocalLength; p <= AnimatedProperty.CameraShiftY; p++) AddChannel(p);
                        else if (!camera.Orthographic || lenses[node.Index].Distance > 0)
                        {
                            var kind = camera.Orthographic ? AnimatedProperty.CameraOrthographicSize : AnimatedProperty.CameraFieldOfView;
                            var source = Read(node.Index, -3, (int)kind, () => buffer[0]);
                            if (source != null) properties.Add(ProjectionTrack(Id(node.Index), kind, source, camera,
                                lenses[node.Index], duration, rate, animation.ReductionError));
                        }
                        AddChannel(AnimatedProperty.CameraNearClipCurve);
                        AddChannel(AnimatedProperty.CameraFarClipCurve);
                        if (aimed.Contains(node.Index)) AddChannel(AnimatedProperty.LookAtRoll);
                    }
                    int m = node.Mesh;
                    if (m < 0) continue;
                    if (importVisibility)
                    {
                        var values = Read(node.Index, -2, -1, () => buffer[0]);
                        if (values != null) visibility.Add(new VisibilityTrack(RendererId(node.Index), values));
                    }
                    if (materialMode != "0" && node.Slots != 0 && (materialMode == "1" || ul_material_layer(scene, m) != 0))
                    {
                        var slots = meshes[m].Slots;
                        // Legacy bindings follow FBX connections. Standard bindings
                        // follow submesh order. The last binding wins on playback.
                        IEnumerable<int> order = Enumerable.Range(0, slots.Length);
                        if (materialMode == "1") order = order.OrderBy(slot => slots[slot]);
                        foreach (int slot in order)
                            MaterialChannels(node, slot, ul_slot(scene, node.Index, slots[slot]));
                    }
                    // Reuse the complete mesh channel order, including unkeyed namesakes.
                    foreach (var channel in meshes[m].Channels)
                    {
                        var weights = Read(m, channel.Deformer, channel.Index, () => buffer[0]);
                        if (weights != null)
                            shapes.Add(new BlendShapeTrack(RendererId(node.Index), channel.Name, channel.NameOccurrence, weights));
                    }
                }
                foreach (var (index, owner, slot) in constraintBindings)
                {
                    var constraint = owner.Constraints[slot];
                    void Add(AnimatedProperty property, int source = -1)
                    {
                        var values = Read(index, -4, (int)property,
                            () => ConstraintValue(property, constraint.Kind, buffer), source);
                        if (values == null) return;
                        if (property is >= AnimatedProperty.RotationOffsetX and <= AnimatedProperty.RotationOffsetZ)
                        {
                            // The importer differentiates the converted Euler samples, including
                            // discontinuities when an angle crosses the principal range.
                            remaining -= 8L * count;
                            if (remaining < 0) throw new InvalidDataException("Animation samples exceed 16 MiB.");
                            var slopes = new float[count];
                            double Time(int k) => k == count - 1 ? duration : k / rate;
                            for (int k = 0; k < count; k++)
                            {
                                int a = Math.Max(0, k - 1), b = Math.Min(count - 1, k + 1);
                                if (b != a) slopes[k] = (float)((values[b] - values[a]) / (Time(b) - Time(a)));
                            }
                            properties.Add(new PropertyTrack(owner.Id, property, values,
                                Enumerable.Range(0, count), slopes, slot, source));
                        }
                        else properties.Add(new PropertyTrack(owner.Id, property, values, [], [], slot, source));
                    }
                    void Vector(AnimatedProperty first, int source = -1)
                    {
                        for (int axis = 0; axis < 3; axis++) Add(first + axis, source);
                    }
                    Add(AnimatedProperty.ConstraintWeight);
                    for (int j = 0; j < constraint.Sources.Count; j++)
                    {
                        Add(AnimatedProperty.ConstraintSourceWeight, j);
                        if (constraint.Kind != ConstraintKind.Parent) continue;
                        Vector(AnimatedProperty.TranslationOffsetX, j);
                        Vector(AnimatedProperty.RotationOffsetX, j);
                    }
                    switch (constraint.Kind)
                    {
                        case ConstraintKind.Position: Vector(AnimatedProperty.TranslationOffsetX); break;
                        case ConstraintKind.Rotation: Vector(AnimatedProperty.RotationOffsetX); break;
                        case ConstraintKind.Scale: Vector(AnimatedProperty.ScaleOffsetX); break;
                        case ConstraintKind.Aim:
                            Vector(AnimatedProperty.RotationOffsetX);
                            Vector(AnimatedProperty.AimVectorX);
                            Vector(AnimatedProperty.UpVectorX);
                            Vector(AnimatedProperty.WorldUpVectorX);
                            break;
                    }
                }
                // Even an explicit event list does not cause an unkeyed take to be imported.
                if (transforms.Count + shapes.Count + visibility.Count + properties.Count + custom.Count == 0)
                {
                    if (!masked) return null;
                    emptyRange = true;
                    duration = extraDuration;
                }
                // An empty slice falls back to one second only without events or curves.
                if (emptyRange)
                {
                    if (clip.Events.Length == 0 && clip.Curves.Length == 0) duration = 1;
                    transforms.Clear();
                    shapes.Clear();
                    visibility.Clear();
                    properties.Clear();
                }
                var motion = emptyRange || (rootBone == null && motionNode == null) ? null :
                    new SceneMotion(Id(root.Index),
                        rootBone == null ? null : ReadMotion(clip, root, synthetic, rootBone, true, count, ref remaining),
                        motionNode == null ? null : ReadMotion(clip, root, synthetic, motionNode, false, count, ref remaining));
                var sampled = new SceneAnimation(clip.Name, start, duration, rate, transforms, shapes,
                    clip.Take, clip.LoopTime, visibility, properties, clip.Events, clip.Mask, clip.Curves.Concat(custom), motion, clip.RootSettings,
                    clip.LoopPose, clip.CycleOffset).WithPlayback(animation.Legacy, clip.WrapMode);
                if (human == null || transforms.Count == 0) return sampled;
                // The extra sample grid holds the body, four IK goals and the muscles.
                remaining -= (long)count * (5 * 7 + FbxHumanMotion.MuscleNames.Length) * sizeof(float);
                if (remaining < 0) throw new InvalidDataException("Animation samples exceed 16 MiB.");
                converter ??= new(result, human);
                return sampled.WithHumanMotion(converter.Convert(sampled));
            }
        }

        readonly record struct BlendChannel(int Deformer, int Index, string Name, int NameOccurrence);
        sealed record Geometry(SceneMesh Mesh, int[] Vertices, int[] Slots, SkinPalette? Skin,
            List<BlendChannel> Channels, List<SceneBlendFrame> Frames);

        readonly record struct VertexKey(int Control, Vector3 Position, Vector4 Color, float Orientation);

        // Measured with independent normal, Mikk tangent and shape sweeps on Unity 6000.0.
        const float WeldDirectionDot = .99884766f;

        // Empirical thresholds from the two-triangle FBX fixtures. Nearness is not
        // transitive, so compare to retained corners instead of using fuzzy hash keys.
        static bool SameCorner(int a, int b, Vector3[]? normals, Vector2[][] uv, Vector4 t, Vector4 u)
        {
            if (normals != null && normals[a] != normals[b] && Vector3.Dot(normals[a], normals[b]) < WeldDirectionDot)
                return false;
            if (t != u && t.X*u.X + t.Y*u.Y + t.Z*u.Z < WeldDirectionDot) return false;
            foreach (var channel in uv)
                if (Vector2.DistanceSquared(channel[a], channel[b]) > .001f * .001f) return false;
            return true;
        }

        // The Editor snaps small Mikk components on both sides of a shape
        // before subtracting its base tangent, not on the delta itself.
        static void CleanTangents(Vector4[] tangents)
        {
            static float Snap(float v) => Math.Abs(v) < .001f ? 0 : v;
            for (int i = 0; i < tangents.Length; i++)
            {
                var t = tangents[i];
                var xyz = new Vector3(Snap(t.X), Snap(t.Y), Snap(t.Z));
                if (xyz != new Vector3(t.X, t.Y, t.Z) && xyz != Vector3.Zero)
                    tangents[i] = new Vector4(Vector3.Normalize(xyz), t.W);
            }
        }

        // Keep collinear triangles with distinct positions. A quad with a collapsed
        // edge becomes a triangle, while a collapsed diagonal removes the whole face.
        int RemoveCollapsedFaces(int m, int[] raw, byte[] quadStart, Vector3[] positions,
            int[] corners, SkinPalette? skin, bool shapes)
        {
            bool Collapsed(int i, int j)
            {
                if (positions[i] != positions[j]) return false;
                int a = corners[i], b = corners[j];
                // A seam may open in another pose. Only positional channels
                // matter here, even when the UVs or normals are discontinuous.
                return a == b || ((skin == null || SameSkin(m, skin, a, b, 1e-6f)) &&
                    (!shapes || ul_same_shape_positions(scene, m, a, b) == 1));
            }
            bool Triangle(int i)
            {
                int a = raw[i * 4 + 1], b = raw[i * 4 + 2], c = raw[i * 4 + 3];
                return !Collapsed(a, b) && !Collapsed(b, c) && !Collapsed(c, a);
            }
            int written = 0;
            void Keep(int i, bool quad)
            {
                if (i != written) Array.Copy(raw, i * 4, raw, written * 4, 4);
                quadStart[written++] = (byte)(quad ? 1 : 0);
            }
            for (int i = 0; i < quadStart.Length; i++)
            {
                if (quadStart[i] == 0)
                {
                    if (Triangle(i)) Keep(i, false);
                    continue;
                }
                // The native bridge emits ACD and ABC.
                if (!Collapsed(raw[i * 4 + 3], raw[(i + 1) * 4 + 2]))
                {
                    bool second = Triangle(i + 1);
                    if (Triangle(i)) Keep(i, second);
                    if (second) Keep(i + 1, false);
                }
                i++;
            }
            return written;
        }

        Geometry ReadGeometry(int m, string meshName)
        {
            var info = new int[8];
            Geometry EmptyMesh() => new(result.AddMesh($"mesh-{m}", [], [], null, null, null, null, null, null, null, readable, wide, meshName), [], [0], null, [], []);
            if (ul_mesh(scene, m, info) == 0)
                throw new InvalidDataException("Invalid FBX mesh.");
            if (info[1] == 0) return EmptyMesh();
            if (info[6] == 0)
                throw new NotSupportedException("Expected FBX mesh normals.");
            var skin = info[4] > 0 && !(animation.Legacy && animation.LegacyGeneration == 0) ? ReadPalette(m) : null;
            if (!importShapes) info[5] = 0;
            var corners = new int[info[0]];
            var positions = new Vector3[corners.Length];
            var ns = new Vector3[corners.Length];
            var ts = tangents ? new Vector4[corners.Length] : null;
            // Unity exposes the primary color layer even when the FBX has additional sets.
            var colors = info[3] > 0 ? new Vector4[corners.Length] : null;
            // ul_corner exposes the first eight UV sets, matching Unity Mesh channels.
            var uv = Enumerable.Range(0, Math.Min(info[2], 8)).Select(_ => new Vector2[corners.Length]).ToArray();
            bool calculateMikk = mikk && uv.Length != 0;
            var data = new float[32];
            // The Editor compares packed Color32 values when welding FBX corners.
            static float ColorChannel(float value) => float.IsFinite(value)
                ? MathF.Floor(Math.Clamp(value, 0, 1) * 255 + .5f) / 255
                : throw new InvalidDataException("Non-finite FBX vertex color.");
            Vector3 Direction(int k) => new(-data[k], data[k+1], data[k+2]);
            for (int i = 0; i < corners.Length; i++)
            {
                corners[i] = ul_corner(scene, m, i, data);
                if (corners[i] < 0) throw new InvalidDataException("Invalid control vertex.");
                positions[i] = Direction(0);
                ns[i] = Direction(3);
                if (ts != null && !calculateMikk && info[7] != 0)
                    ts[i] = Tangent(ns[i].LengthSquared() > 0 ? Vector3.Normalize(ns[i]) : ns[i], Direction(6), Direction(9));
                if (colors != null) colors[i] = new(ColorChannel(data[12]), ColorChannel(data[13]),
                    ColorChannel(data[14]), ColorChannel(data[15]));
                for (int j = 0; j < uv.Length; j++) uv[j][i] = new(data[16 + j*2], data[17 + j*2]);
            }

            // The effective UV0 drives MikkTSpace on both the base and deformed mesh.
            if (swapUVs && uv.Length >= 2) (uv[0], uv[1]) = (uv[1], uv[0]);
            var raw = new int[checked(info[1] * 4)];
            var quadStart = new byte[info[1]];
            if (ul_mesh_triangles(scene, m, raw, quadStart, info[1]) != info[1])
                throw new InvalidDataException("Could not triangulate FBX polygons.");
            int triangleCount = RemoveCollapsedFaces(m, raw, quadStart, positions, corners, skin, info[5] > 0);
            if (triangleCount == 0) return EmptyMesh();
            // Unity orders slots by first use in the polygon stream.
            bool keepQuads = FbxModel.GetSetting(meshSettings, "keepQuads") == "1";
            var groups = Enumerable.Range(0, triangleCount).GroupBy(i => (
                Slot: raw[i*4], Quad: keepQuads && (quadStart[i] != 0 || i > 0 && quadStart[i-1] != 0))).ToArray();
            var indices = new List<int>();
            var starts = new List<int>();
            bool generateNormals = normals && (calculateNormals || info[6] == 2);
            bool legacyShapes = legacyShapeNormals && normals && info[5] > 0;
            bool shapeNormals = normals && (legacyShapes || shapeMode != "2");
            bool importShapeNormals = shapeNormals && !legacyShapes && !calculateNormals && shapeMode == "0";
            int[]? shapeGroups = null;
            string weighting = normalMode;
            if (legacyShapes && !generateNormals)
            {
                // Legacy Import uses equal face weights when smoothing data exists.
                // Otherwise the authored normals stay fixed throughout the shape.
                shapeGroups = new int[ns.Length];
                int mapping = ul_shape_smoothing_groups(scene, m, shapeGroups, shapeGroups.Length);
                if (mapping < 0) throw new InvalidDataException("Invalid FBX smoothing groups.");
                shapeNormals = generateNormals = mapping != 0;
                if (!shapeNormals) shapeGroups = null;
                weighting = "1";
            }
            void AppendTriangle(int k, bool trackFaces)
            {
                if (trackFaces && (k == 0 || quadStart[k-1] == 0)) starts.Add(indices.Count);
                indices.Add(raw[k*4+1]);
                indices.Add(raw[k*4+3]);
                indices.Add(raw[k*4+2]);
            }

            // Smoothing pairs edges in FBX polygon order, before separating material slots.
            bool calculateShapes = shapeNormals && info[5] > 0 && !importShapeNormals &&
                (legacyShapes || shapeMode == "1" || calculateNormals);
            if (generateNormals || calculateShapes)
            {
                for (int k = 0; k < triangleCount; k++) AppendTriangle(k, true);
                starts.Add(indices.Count);
                var mapping = shapeGroups ?? NormalGroups(m, positions, indices, starts);
                if (generateNormals) GenerateNormals(positions, indices, starts, ns, mapping, weighting);
                shapeGroups = calculateShapes && weighting != "0" ? mapping : null;
            }
            if (!generateNormals || groups.Length > 1)
            {
                indices.Clear();
                starts.Clear();
                bool trackFaces = keepQuads || calculateMikk || (shapeNormals && info[5] > 0);
                foreach (var group in groups)
                    foreach (int k in group) AppendTriangle(k, trackFaces);
                if (trackFaces) starts.Add(indices.Count);
            }
            // MikkTSpace uses exact source attributes to identify tangent groups.
            // Even a small normal difference can split both ends of a shared edge.
            Vector4[]? perCorner = null;
            if (calculateMikk)
            {
                perCorner = new Vector4[indices.Count];
                if (ul_mikk_faces(positions.Length, indices.Count, indices.ToArray(), starts.Count - 1,
                        starts.ToArray(), positions, ns, uv[0], perCorner) != 1)
                    throw new InvalidDataException("Cannot generate MikkTSpace tangents.");
                CleanTangents(perCorner);
            }
            for (int i = 0; i < ns.Length; i++)
                if (ns[i].LengthSquared() > 0) ns[i] = Vector3.Normalize(ns[i]);

            // Compute tangent directions before rounding coordinates to Unity units.
            for (int i = 0; i < positions.Length; i++) positions[i] *= scale;
            {
                // Distinct FBX control points may share a rendered vertex only if all
                // retained deformations agree. Keep the first point for later frame reads.
                bool SameDeformation(int a, int b) => a == b ||
                    ((skin == null || SameSkin(m, skin, a, b)) &&
                     (info[5] == 0 || ul_same_shapes(scene, m, a, b, importShapeNormals ? 1 : 0) == 1));
                var heads = new Dictionary<VertexKey, int>();
                var next = new List<int>();
                var sources = new List<int>();
                var retained = new List<Vector4>();
                float orientation = 0;
                int face = 0;
                for (int k = 0; k < indices.Count; k++)
                {
                    int i = indices[k];
                    Vector4 tangent = perCorner?[k] ?? ts?[i] ?? default;
                    if (perCorner != null || info[7] != 0) orientation = tangent.W;
                    else if (ts != null && uv.Length != 0 && (keepQuads ? k == starts[face] : k % 3 == 0))
                    {
                        // A folded UV quad must share its diagonal even when the two
                        // triangles have opposite UV orientations.
                        if (keepQuads) face++;
                        var a = uv[0][i];
                        var b = uv[0][indices[k+1]] - a;
                        var c = uv[0][indices[k+2]] - a;
                        orientation = Math.Sign(b.X * c.Y - b.Y * c.X);
                    }
                    // Disabling weld prevents merging separate control points,
                    // not sharing continuous corners of the same point.
                    int control = weld ? -1 : corners[i];
                    var key = new VertexKey(control, positions[i], colors?[i] ?? default, orientation);
                    int head = heads.GetValueOrDefault(key, -1);
                    int index = head;
                    while (index >= 0 &&
                        (!SameCorner(i, sources[index], normals ? ns : null, uv, tangent, retained[index]) ||
                         !SameDeformation(corners[i], corners[sources[index]])))
                        index = next[index];
                    if (index < 0)
                    {
                        index = sources.Count;
                        heads[key] = index;
                        next.Add(head);
                        sources.Add(i);
                        retained.Add(tangent);
                    }
                    indices[k] = index;
                }
                T[] Compact<T>(T[] values) => sources.Select(i => values[i]).ToArray();
                // Preserve smoothing across UV and tangent splits. Group IDs
                // still refer to pre-weld corners, so compact their range too.
                if (shapeGroups != null)
                {
                    var ids = new Dictionary<int, int>();
                    shapeGroups = Compact(shapeGroups);
                    for (int i = 0; i < shapeGroups.Length; i++)
                    {
                        ids.TryAdd(shapeGroups[i], i);
                        shapeGroups[i] = ids[shapeGroups[i]];
                    }
                }
                corners = Compact(corners);
                positions = Compact(positions);
                ns = Compact(ns);
                if (ts != null) ts = retained.ToArray();
                if (colors != null) colors = Compact(colors);
                for (int i = 0; i < uv.Length; i++) uv[i] = Compact(uv[i]);
            }
            // With no UV or authored tangent, the default importer uses the same value on every axis.
            if (ts != null && mikk && uv.Length == 0 && info[7] == 0)
                Array.Fill(ts, new Vector4(1, 0, 0, -1));
            else if (ts != null && !calculateMikk && info[7] == 0)
                GenerateTangents(positions, ns, uv.FirstOrDefault(), indices, ts);
            var copies = new List<int>();
            int length = positions.Length;
            var channels = new List<BlendChannel>();
            var frames = ReadFrames(m, info[5], channels, corners, positions, ns, calculateMikk ? uv[0] : null,
                perCorner, indices, info[5] > 0 && shapeNormals ? starts.ToArray() : Array.Empty<int>(), copies, importShapeNormals, shapeGroups, weighting);
            if (copies.Count != 0)
            {
                positions = Expand(positions, length, copies);
                corners = Expand(corners, length, copies);
                ns = Expand(ns, length, copies);
                if (ts != null)
                {
                    ts = Expand(ts, length, copies);
                    // A split may recover a different original tangent on the second face.
                    if (perCorner != null)
                        for (int k = indices.Count - 1; k >= 0; k--)
                            if (indices[k] >= length) ts[indices[k]] = perCorner[k];
                }
                if (colors != null) colors = Expand(colors, length, copies);
                for (int i = 0; i < uv.Length; i++) uv[i] = Expand(uv[i], length, copies);
            }
            if (axes.Bake)
            {
                axes.BakeMesh(positions, ns, ts, indices, mikk && uv.Length == 0 && info[7] == 0);
                for (int i = 0; i < frames.Count; i++)
                {
                    var f = frames[i];
                    frames[i] = new SceneBlendFrame(f.Name, f.NameOccurrence, f.FrameWeight, f.DeltaVertices.Select(axes.Direction),
                        f.DeltaNormals.Select(axes.Direction), f.DeltaTangents.Select(axes.Direction), f.Weight);
                }
            }
            var quadSubMeshes = new List<int>();
            int offset = 0;
            for (int i = 0; i < groups.Length; i++)
            {
                int end = offset + groups[i].Count() * 3;
                if (groups[i].Key.Quad)
                {
                    quadSubMeshes.Add(i);
                    // Mirroring produces ACB, ADC. Exchange the triangles to restore ADC, ACB.
                    if (axes.ReversesWinding)
                        for (int j = offset; j < end; j += 6)
                            for (int k = j; k < j + 3; k++)
                                (indices[k], indices[k + 3]) = (indices[k + 3], indices[k]);
                }
                offset = end;
            }
            Vector2[]? lightmap = null;
            if (meshSettings != null && FbxModel.GetSetting(meshSettings, "generateSecondaryUV") == "1")
            {
                var quads = new HashSet<int>();
                offset = 0;
                foreach (var group in groups)
                {
                    int end = offset + group.Count() * 3;
                    if (group.Key.Quad)
                        for (int j = offset; j < end; j += 6) quads.Add(j);
                    offset = end;
                }
                var map = SecondaryUV.Generate(meshSettings, positions, indices, quads, out lightmap);
                T[] Remap<T>(IReadOnlyList<T> values) => values.Count == 0 ? [] : map.Select(i => values[i]).ToArray();
                positions = Remap(positions);
                corners = Remap(corners);
                ns = Remap(ns);
                if (ts != null) ts = Remap(ts);
                if (colors != null) colors = Remap(colors);
                for (int i = 0; i < uv.Length; i++) uv[i] = Remap(uv[i]);
                for (int i = 0; i < frames.Count; i++)
                {
                    var f = frames[i];
                    frames[i] = new SceneBlendFrame(f.Name, f.NameOccurrence, f.FrameWeight, Remap(f.DeltaVertices),
                        Remap(f.DeltaNormals), Remap(f.DeltaTangents), f.Weight);
                }
            }
            var extra = Enumerable.Range(1, Math.Max(0, uv.Length-1))
                .ToDictionary(i => i, i => (IReadOnlyList<Vector2>)uv[i]);
            if (lightmap != null) extra[1] = lightmap;
            var mesh = result.AddMesh($"mesh-{m}", positions, indices, normals ? ns : null, ts, colors,
                uv.FirstOrDefault(), groups.Length > 1 ? groups.Select(g => g.Count()*3) : null, extra, quadSubMeshes, readable, wide, meshName);
            return new Geometry(mesh, corners, groups.Select(g => g.Key.Slot).ToArray(), skin, channels, frames);
        }

        // Quads reach the renderer as ABC, ACD. Use the original boundary
        // for smoothing and the cross of the diagonals for the face area vector.
        static IEnumerable<(int Corner, int Next, int Previous, Vector3 Cross)> NormalCorners(
            Vector3[] positions, IReadOnlyList<int> indices, IReadOnlyList<int> starts)
        {
            for (int f = 0; f + 1 < starts.Count; f++)
            {
                int i = starts[f];
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                bool quad = starts[f + 1] - i == 6;
                int d = quad ? indices[i + 5] : a;
                var cross = Vector3.Cross(positions[b] - positions[d], positions[c] - positions[a]);
                if (cross.LengthSquared() == 0) continue;
                yield return (a, b, quad ? d : c, cross);
                yield return (b, c, a, cross);
                yield return (c, d, b, cross);
                if (quad) yield return (d, a, c, cross);
            }
        }

        // A chain of smooth edges joins all incident corners, even if the two
        // end faces exceed the angle limit. A shared position alone is insufficient.
        void JoinSmoothEdges(Vector3[] positions, List<int> indices, List<int> starts, int[] groups)
        {
            int Root(int i)
            {
                while (i != groups[i])
                {
                    groups[i] = groups[groups[i]];
                    i = groups[i];
                }
                return i;
            }

            // Pair opposite half-edges in input order. Keep the common single
            // pending edge inline and allocate a queue only for non-manifold edges.
            var edges = new Dictionary<(Vector3, Vector3), (int From, int To, Vector3 Normal)>();
            Dictionary<(Vector3, Vector3), Queue<(int, int, Vector3)>>? pending = null;
            foreach (var (a, b, _, cross) in NormalCorners(positions, indices, starts))
            {
                var normal = Vector3.Normalize(cross);
                var reverse = (positions[b], positions[a]);
                if (edges.Remove(reverse, out var other))
                {
                    if (pending != null && pending.TryGetValue(reverse, out var queue))
                    {
                        edges.Add(reverse, queue.Dequeue());
                        if (queue.Count == 0) pending.Remove(reverse);
                    }
                    if (Vector3.Dot(normal, other.Normal) >= smoothingCosine)
                    {
                        groups[Root(a)] = Root(other.To);
                        groups[Root(b)] = Root(other.From);
                    }
                }
                else
                {
                    var key = (positions[a], positions[b]);
                    if (edges.TryAdd(key, (a, b, normal))) continue;
                    pending ??= new();
                    if (!pending.TryGetValue(key, out var queue)) pending.Add(key, queue = new());
                    queue.Enqueue((a, b, normal));
                }
            }
            for (int i = 0; i < groups.Length; i++) groups[i] = Root(i);
        }

        int[] NormalGroups(int mesh, Vector3[] positions, List<int> indices, List<int> starts)
        {
            var groups = new int[positions.Length];
            bool legacy = normalMode == "0";
            int mapping = !legacy && smoothingSource is "0" or "1"
                ? ul_smoothing_groups(scene, mesh, groups, groups.Length) : 0;
            if (mapping < 0) throw new InvalidDataException("Invalid FBX smoothing groups.");
            if (mapping == 0)
                for (int i = 0; i < groups.Length; i++) groups[i] = i;
            if (!legacy && mapping == 0 && smoothingSource is "0" or "2")
                JoinSmoothEdges(positions, indices, starts, groups);
            return groups;
        }

        static Vector3 WeightedNormal(Vector3[] positions, int a, int b, int c, Vector3 cross, string mode)
        {
            float area = cross.Length();
            if (mode is "0" or "1") return cross / area;
            if (mode == "2") return cross;
            var next = positions[b] - positions[a];
            var previous = positions[c] - positions[a];
            float angle = MathF.Atan2(Vector3.Cross(next, previous).Length(), Vector3.Dot(next, previous));
            return (mode == "3" ? cross / area : cross) * angle;
        }

        void GenerateNormals(Vector3[] positions, List<int> indices, List<int> starts, Vector3[] ns,
            int[] groups, string weighting)
        {
            bool legacy = weighting == "0";
            var sums = new Vector3[groups.Length];
            foreach (var (a, b, c, cross) in NormalCorners(positions, indices, starts))
                sums[groups[a]] += WeightedNormal(positions, a, b, c, cross, weighting);
            // Legacy compares each corner with every coincident corner independently.
            var heads = new Dictionary<Vector3, int>();
            if (legacy)
            {
                for (int i = 0; i < ns.Length; i++)
                {
                    groups[i] = heads.GetValueOrDefault(positions[i], -1);
                    heads[positions[i]] = i;
                }
            }
            Array.Clear(ns);
            for (int i = 0; i < ns.Length; i++)
            {
                Vector3 sum = default;
                if (legacy)
                {
                    if (sums[i].LengthSquared() == 0) continue;
                    var direction = Vector3.Normalize(sums[i]);
                    for (int j = heads[positions[i]]; j >= 0; j = groups[j])
                        if (i == j || Vector3.Dot(direction, sums[j]) >= smoothingCosine * sums[j].Length())
                            sum += sums[j];
                }
                else sum = sums[groups[i]];
                if (sum.LengthSquared() > 0) ns[i] = Vector3.Normalize(sum);
            }
        }

        static Vector4 Tangent(Vector3 n, Vector3 u, Vector3 v)
        {
            u -= n * Vector3.Dot(n, u);
            if (u.LengthSquared() < 1e-12f)
                u = Vector3.Cross(MathF.Abs(n.Y) < .999f ? Vector3.UnitY : Vector3.UnitX, n);
            u = Vector3.Normalize(u);
            return new Vector4(u, Vector3.Dot(Vector3.Cross(n, u), v) > 0 ? 1 : -1);
        }

        static void GenerateTangents(Vector3[] p, Vector3[] n, Vector2[]? uv, List<int> indices, Vector4[] result)
        {
            var u = new Vector3[p.Length];
            var v = new Vector3[p.Length];
            if (uv != null)
                for (int i = 0; i < indices.Count; i += 3)
                {
                    int a = indices[i], b = indices[i+1], c = indices[i+2];
                    var st = uv[b] - uv[a];
                    var pq = uv[c] - uv[a];
                    float det = st.X * pq.Y - st.Y * pq.X;
                    if (MathF.Abs(det) < 1e-12f) continue;
                    var du = ((p[b]-p[a])*pq.Y - (p[c]-p[a])*st.Y) / det;
                    var dv = ((p[c]-p[a])*st.X - (p[b]-p[a])*pq.X) / det;
                    for (int j = i; j < i+3; j++) { u[indices[j]] += du; v[indices[j]] += dv; }
                }
            for (int i = 0; i < p.Length; i++) result[i] = Tangent(n[i], u[i], v[i]);
        }

        // Reuse raw buffers for both weld comparisons and the final scene weights.
        int[] weightBones = [];
        float[] weightValues = [];

        int ReadInfluences(int m, SkinPalette skin, int vertex, Span<(int Bone, float Weight)> output)
        {
            if (skin.Remap.Length == 0) return 0;
            int size = ul_weights(scene, m, vertex, weightBones.Length, weightBones, weightValues);
            if (size < 0) throw new InvalidDataException("Invalid skin control vertex.");
            if (size > weightBones.Length)
            {
                weightBones = new int[size];
                weightValues = new float[size];
                if (ul_weights(scene, m, vertex, size, weightBones, weightValues) != size)
                    throw new InvalidDataException("Invalid influence count.");
            }
            // ufbx orders influences by decreasing raw weight. Apply the
            // importer threshold before normalization, keeping the strongest.
            double sum = 0;
            int kept = 0;
            int fallback = -1;
            for (int j = 0; j < size; j++)
            {
                float weight = weightValues[j];
                if (!float.IsFinite(weight)) throw new InvalidDataException("Invalid bone weight.");
                int bone = skin.Remap[weightBones[j]];
                if (bone < 0 || weight < 0) continue;
                // A zero-only assignment keeps the first explicitly listed bone.
                if (fallback < 0) fallback = bone;
                if (kept < maxBones && weight > 0 && (kept == 0 || weight >= minWeight))
                {
                    output[kept++] = (bone, weight);
                    sum += weight;
                }
            }
            if (kept == 0)
            {
                output[0] = (Math.Max(0, fallback), 1);
                return 1;
            }
            for (int j = 0; j < kept; j++)
                output[j] = (output[j].Bone, (float)(output[j].Weight / sum));
            return kept;
        }

        bool SameSkin(int mesh, SkinPalette skin, int a, int b, float tolerance = 0)
        {
            Span<(int Bone, float Weight)> left = stackalloc (int, float)[maxBones];
            Span<(int Bone, float Weight)> right = stackalloc (int, float)[maxBones];
            int count = ReadInfluences(mesh, skin, a, left);
            if (count != ReadInfluences(mesh, skin, b, right)) return false;
            for (int i = 0; i < count; i++)
                if (left[i].Bone != right[i].Bone || MathF.Abs(left[i].Weight - right[i].Weight) > tolerance)
                    return false;
            return true;
        }

        sealed record SkinPalette(int[] Nodes, SceneBone[] Bones, int[] Remap, int Root);

        SkinPalette? ReadPalette(int m)
        {
            int count = ul_bones(scene, m);
            if (count < 0) throw new InvalidDataException("Invalid FBX skin.");
            if (skeleton is { Length: 0 } || count == 0 && skeleton == null) return null;
            var palette = skeleton ?? new int[count];
            var slots = skeleton?.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
            var bones = new SceneBone[palette.Length];
            var remap = new int[count];
            var matrix = new float[12];
            for (int i = 0; i < count; i++)
            {
                int index = ul_bone(scene, m, i, matrix);
                if (index < 0) throw new InvalidDataException("Missing skin bone.");
                int slot = remap[i] = slots == null ? i : slots.GetValueOrDefault(index, -1);
                if (slot < 0) continue;
                // ufbx columns become Numerics rows. Conjugate by the X reflection.
                var pose = new Matrix4x4(
                    matrix[0], -matrix[1], -matrix[2], 0,
                    -matrix[3], matrix[4], matrix[5], 0,
                    -matrix[6], matrix[7], matrix[8], 0,
                    -matrix[9]*scale, matrix[10]*scale, matrix[11]*scale, 1);
                if (slots == null) palette[slot] = index;
                bones[slot] = new SceneBone(Id(index), axes.BindPose(pose));
            }
            for (int i = 0; i < bones.Length; i++)
                bones[i] ??= new SceneBone(Id(palette[i]), Matrix4x4.Identity);

            return new SkinPalette(palette, bones, remap, SkinRoot(palette, bones));
        }

        // A common Transform ancestor is not necessarily a bone. Prefer the largest
        // palette subtree, then deeper roots and the last equal candidate.
        int SkinRoot(int[] palette, SceneBone[] bones)
        {
            var singular = new HashSet<int>();
            var sizes = new Dictionary<int, int>();
            var order = new List<int>();
            var depth = new Dictionary<int, int> { [-1] = -1 };
            var pending = new Stack<int>();
            foreach (int id in palette)
            {
                for (int index = id; !depth.ContainsKey(index); index = nodes[index].Parent)
                    pending.Push(index);
                while (pending.TryPop(out int index))
                {
                    depth.Add(index, depth[nodes[index].Parent] + 1);
                    var node = nodes[index];
                    if (singular.Contains(node.Parent) || Array.IndexOf(node.Trs, 0f, 7, 3) >= 0)
                        singular.Add(index);
                    sizes.Add(index, 0);
                    order.Add(index);
                }
                sizes[id]++;
            }
            for (int i = order.Count - 1; i >= 0; i--)
            {
                int parent = nodes[order[i]].Parent;
                if (parent >= 0) sizes[parent] += sizes[order[i]];
            }
            // Unity stores a zero bind matrix for bones under a collapsed scale axis.
            for (int i = 0; i < palette.Length; i++)
                if (singular.Contains(palette[i])) bones[i] = new SceneBone(bones[i].NodeId, default);
            int root = palette[0];
            foreach (int id in palette)
                if (sizes[id] > sizes[root] || sizes[id] == sizes[root] && depth[id] >= depth[root])
                    root = id;
            return root;
        }

        IEnumerable<SceneBlendFrame> InstanceFrames(Node node, Geometry geometry)
        {
            // Imported mesh frames are shared. Per-model properties must
            // not change the initial pose of another instance of the mesh.
            int channelIndex = -1;
            float weight = 0;
            foreach (var frame in geometry.Frames)
            {
                if (channelIndex < 0 || geometry.Channels[channelIndex].Name != frame.Name ||
                    geometry.Channels[channelIndex].NameOccurrence != frame.NameOccurrence)
                {
                    var channel = geometry.Channels[++channelIndex];
                    if (importShapeWeights)
                    {
                        int result = ul_shape_property(scene, node.Mesh, node.Index, channel.Deformer, channel.Index, out weight);
                        if (result < 0) throw new InvalidDataException("Invalid FBX blend channel property.");
                        if (result == 0) weight = frame.Weight;
                    }
                    else weight = 0;
                }
                yield return frame.Weight == weight ? frame : new SceneBlendFrame(frame.Name, frame.NameOccurrence,
                    frame.FrameWeight, frame.DeltaVertices, frame.DeltaNormals, frame.DeltaTangents, weight);
            }
        }

        void Deform(SceneNode item, Node node, Geometry geometry)
        {
            var weights = new List<SceneInfluence>();
            if (geometry.Skin is { Remap.Length: > 0 } skin)
            {
                var influences = new (int Bone, float Weight)[maxBones];
                for (int i = 0; i < geometry.Vertices.Length; i++)
                {
                    int kept = ReadInfluences(node.Mesh, skin, geometry.Vertices[i], influences);
                    for (int j = 0; j < kept; j++)
                        weights.Add(new SceneInfluence(i, influences[j].Bone, influences[j].Weight));
                }
            }
            var settings = SkinBounds(geometry, weights);
            if (animation.Legacy && animation.LegacyGeneration == 0)
            {
                item.SetStaticBlendShapes(InstanceFrames(node, geometry), settings.MeshBounds);
                return;
            }
            var root = geometry.Skin == null ? null : Id(geometry.Skin.Root);
            item.SetDeformation(geometry.Skin?.Bones ?? [], weights, InstanceFrames(node, geometry), root, settings);
        }

        static (Vector3[] Min, Vector3[] Max) VertexBounds(Geometry geometry)
        {
            // Blend shape displacements expand the bounds even at zero initial weight.
            var vertices = geometry.Mesh.Vertices;
            var min = vertices.ToArray();
            var max = vertices.ToArray();
            foreach (var frame in geometry.Frames)
            {
                int i = 0;
                foreach (var delta in frame.DeltaVertices)
                {
                    var p = vertices[i] + delta;
                    min[i] = Vector3.Min(min[i], p);
                    max[i] = Vector3.Max(max[i], p);
                    i++;
                }
            }
            return (min, max);
        }

        SceneSkinnedRenderer SkinBounds(Geometry geometry, List<SceneInfluence> weights)
        {
            var (min, max) = VertexBounds(geometry);
            var mesh = Bounds(min.Aggregate(Vector3.Min), max.Aggregate(Vector3.Max));
            if (geometry.Skin is not { } skin || weights.Count == 0) return new SceneSkinnedRenderer(mesh, mesh, !animation.Legacy);
            var bones = skin.Bones;

            // Enclose all vertices affected by each bone separately, regardless of weight.
            var low = Enumerable.Repeat(new Vector3(float.MaxValue), bones.Length).ToArray();
            var high = Enumerable.Repeat(new Vector3(float.MinValue), bones.Length).ToArray();
            foreach (var w in weights)
            {
                int b = w.Bone;
                Include(ref low[b], ref high[b], Bounds(min[w.Vertex], max[w.Vertex]), bones[b].BindPose);
            }
            var synthetic = nodes.Single(n => n.Synthetic);
            var transforms = new Dictionary<int, Matrix4x4> { [synthetic.Index] = Matrix4x4.Identity };
            Matrix4x4 ToRoot(int index)
            {
                if (transforms.TryGetValue(index, out var transform)) return transform;
                var path = new Stack<int>();
                while (!transforms.TryGetValue(index, out transform))
                {
                    path.Push(index);
                    index = nodes[index].Parent;
                }
                while (path.TryPop(out int next))
                {
                    var n = nodes[next];
                    var pose = Local(n, synthetic, n.Trs);
                    transform = Matrix4x4.CreateScale(pose.Scale) * Matrix4x4.CreateFromQuaternion(pose.Rotation)
                        * Matrix4x4.CreateTranslation(pose.Position) * transform;
                    transforms.Add(next, transform);
                }
                return transform;
            }
            if (!Matrix4x4.Invert(ToRoot(skin.Root), out var inverse))
            {
                // Keep offsets along the remaining axes of a collapsed skeleton.
                static float Reciprocal(float v) => v == 0 ? 0 : 1 / v;
                inverse = Matrix4x4.Identity;
                for (int i = skin.Root; i != synthetic.Index; i = nodes[i].Parent)
                {
                    var pose = Local(nodes[i], synthetic, nodes[i].Trs);
                    var s = pose.Scale;
                    inverse = Matrix4x4.CreateTranslation(-pose.Position)
                        * Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(pose.Rotation))
                        * Matrix4x4.CreateScale(Reciprocal(s.X), Reciprocal(s.Y), Reciprocal(s.Z)) * inverse;
                }
            }
            var lower = new Vector3(float.MaxValue);
            var upper = new Vector3(float.MinValue);
            for (int i = 0; i < bones.Length; i++)
                if (low[i].X <= high[i].X)
                    Include(ref lower, ref upper, Bounds(low[i], high[i]), ToRoot(skin.Nodes[i]) * inverse);
            return new SceneSkinnedRenderer(mesh, Bounds(lower, upper), false);

            static SceneBounds Bounds(Vector3 a, Vector3 b) => new(a * .5f + b * .5f, b * .5f - a * .5f);

            static void Include(ref Vector3 low, ref Vector3 high, SceneBounds bounds, Matrix4x4 m)
            {
                var center = Vector3.Transform(bounds.Center, m);
                var e = bounds.Extents;
                var size = Vector3.Abs(new Vector3(m.M11, m.M12, m.M13)) * e.X
                         + Vector3.Abs(new Vector3(m.M21, m.M22, m.M23)) * e.Y
                         + Vector3.Abs(new Vector3(m.M31, m.M32, m.M33)) * e.Z;
                low = Vector3.Min(low, center - size);
                high = Vector3.Max(high, center + size);
            }
        }

        // Each new vertex duplicates one existing vertex, including its skin and
        // all older frames. A later frame may split either copy again.
        static T[] Expand<T>(IReadOnlyList<T> source, int length, List<int> copies)
        {
            var result = new T[length + copies.Count];
            int i = 0;
            foreach (T value in source) result[i++] = value;
            for (; i < result.Length; i++) result[i] = result[copies[i - length]];
            return result;
        }

        List<SceneBlendFrame> ReadFrames(int m, int blends, List<BlendChannel> bindings, int[] vertices, Vector3[] positions,
            Vector3[] ns, Vector2[]? uv, Vector4[]? baseTangents, List<int> indices, int[] starts, List<int> copies,
            bool importShapeNormals, int[]? shapeGroups, string weighting)
        {
            bool shapeNormals = starts.Length != 0;
            var frames = new List<SceneBlendFrame>();
            if (blends == 0) return frames;
            int length = vertices.Length;
            var original = shapeNormals ? indices.ToArray() : Array.Empty<int>();
            Vector4[] Tangents(Vector3[] p, Vector3[] n, int[] corners, Vector2[] texcoords)
            {
                var result = new Vector4[original.Length];
                if (ul_mikk_faces(p.Length, corners.Length, corners, starts.Length - 1,
                        starts, p, n, texcoords, result) != 1)
                    throw new InvalidDataException("Cannot generate blend shape tangents.");
                // An edge can retain a tiny component while its squared length
                // rounds to zero. Mikk normalizes it to NaN instead of handling
                // the face as degenerate. Retry on coincident positions only in
                // the tangent input, preserving the authored vertex deltas.
                if (Array.Exists(result, t => !float.IsFinite(t.LengthSquared())))
                {
                    var welded = (Vector3[])p.Clone();
                    for (int k = 0; k < corners.Length; k++)
                    {
                        int a = corners[k], b = corners[k % 3 == 2 ? k - 2 : k + 1];
                        if (p[a] != p[b] && Vector3.DistanceSquared(p[a], p[b]) == 0)
                            welded[b] = welded[a];
                    }
                    if (ul_mikk_faces(welded.Length, corners.Length, corners, starts.Length - 1,
                            starts, welded, n, texcoords, result) != 1)
                        throw new InvalidDataException("Cannot regenerate blend shape tangents.");
                }
                CleanTangents(result);
                return result;
            }
            // A later channel may separate corners that share a vertex in this frame.
            // Keep only deviations from each retained representative until topology is final.
            var normalChanges = new List<(int Frame, int Corner, Vector3 Value)>();
            var tangentChanges = new List<(int Frame, int Corner, Vector3 Value)>();
            // A rendered quad has corners [a,b,c,a,c,d]. Its diagonal is not
            // a face boundary for either imported or calculated shape normals.
            int[]? quadByTriangle = null;
            if (importShapeNormals && starts.Length - 1 < original.Length / 3)
            {
                quadByTriangle = new int[original.Length / 3];
                Array.Fill(quadByTriangle, -1);
                for (int f = 0; f + 1 < starts.Length; f++)
                    if (starts[f+1] - starts[f] == 6)
                        quadByTriangle[starts[f]/3] = quadByTriangle[starts[f]/3+1] = starts[f];
            }
            var basis = !shapeNormals || uv == null ? null : Tangents(positions, ns, original, uv);
            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int d = 0; d < blends; d++)
            {
                int channels = ul_shapes(scene, m, d);
                if (channels < 0) throw new InvalidDataException("Invalid blend deformer.");
                for (int c = 0; c < channels; c++)
                {
                    string label = Text(ul_shape(scene, m, d, c, out int count, out float current));
                    if (count <= 0) throw new InvalidDataException("Missing blend shape frame.");
                    int occurrence = occurrences.GetValueOrDefault(label);
                    occurrences[label] = occurrence + 1;
                    bindings.Add(new BlendChannel(d, c, label, occurrence));
                    for (int i = 0; i < count; i++)
                    {
                        var xyz = new float[checked(length * 3)];
                        if (ul_frame(scene, m, d, c, i, out float target, length, vertices, xyz) != 1)
                            throw new InvalidDataException("Invalid blend frame.");
                        var deltas = new Vector3[length];
                        for (int j = 0; j < length; j++)
                            deltas[j] = new Vector3(-xyz[j*3], xyz[j*3+1], xyz[j*3+2]) * scale;
                        int authored = importShapeNormals ? ul_frame_normals(scene, m, d, c, i, length, vertices, xyz) : 0;
                        if (authored < 0) throw new InvalidDataException("Invalid blend frame normals.");
                        Vector3[]? dn = null;
                        if (importShapeNormals)
                        {
                            // Import mode keeps untouched vertices fixed. Moved vertices with
                            // no normal offset use the deformed face normal at each corner.
                            var fallback = new bool[length];
                            dn = new Vector3[length];
                            for (int j = 0; j < length; j++)
                            {
                                var offset = authored == 0 ? Vector3.Zero : new Vector3(-xyz[j*3], xyz[j*3+1], xyz[j*3+2]);
                                // Unity 6000.0 compares each component, including the boundary.
                                if (Math.Abs(offset.X) <= 1e-6f && Math.Abs(offset.Y) <= 1e-6f &&
                                    Math.Abs(offset.Z) <= 1e-6f) offset = Vector3.Zero;
                                var changed = ns[j] + offset;
                                fallback[j] = offset == Vector3.Zero && deltas[j] != Vector3.Zero;
                                if (offset != Vector3.Zero && changed.LengthSquared() > 0)
                                    dn[j] = Vector3.Normalize(changed) - ns[j];
                            }
                            if (Array.IndexOf(fallback, true) >= 0)
                            {
                                Vector3 Point(int v) => positions[v] + deltas[v];
                                var offsets = dn;
                                dn = SplitCorners(indices, length, copies, frames.Count, normalChanges, k =>
                                {
                                    int v = original[k];
                                    if (!fallback[v]) return offsets[v];
                                    int q = quadByTriangle?[k / 3] ?? -1;
                                    if (q >= 0)
                                    {
                                        var (next, previous) = (k - q) switch
                                        {
                                            0 or 3 => (1, 5),
                                            1 => (2, 0),
                                            2 or 4 => (5, 1),
                                            _ => (0, 2)
                                        };
                                        var point = Point(v);
                                        var corner = Vector3.Cross(Point(original[q+next]) - point, Point(original[q+previous]) - point);
                                        return corner.LengthSquared() > 0 ? Vector3.Normalize(corner) - ns[v] : Vector3.Zero;
                                    }
                                    int first = k - k % 3;
                                    var a = Point(original[first]);
                                    var face = Vector3.Cross(Point(original[first+1]) - a, Point(original[first+2]) - a);
                                    return face.LengthSquared() > 0 ? Vector3.Normalize(face) - ns[v] : Vector3.Zero;
                                });
                            }
                        }
                        else if (shapeNormals) dn = NormalDeltas(positions, ns, original, starts, deltas, shapeGroups, weighting);
                        Vector3[]? dt = null;
                        if (basis != null && dn != null)
                        {
                            var p = new Vector3[length];
                            var n = new Vector3[length];
                            for (int j = 0; j < length; j++)
                            {
                                p[j] = positions[j] + deltas[j];
                                n[j] = ns[j] + dn[j];
                            }
                            Vector4[] shaped;
                            if (dn.Length > length)
                            {
                                n = Expand(ns, length, copies);
                                for (int j = 0; j < n.Length; j++) n[j] += dn[j];
                                shaped = Tangents(Expand(p, length, copies), n, indices.ToArray(), Expand(uv!, length, copies));
                            }
                            else shaped = Tangents(p, n, original, uv!);
                            // Compare final directions. Two close base tangents can converge
                            // or diverge even when their changes suggest the opposite.
                            // Recalculation uses scaled, welded positions. Apply its delta
                            // to the actual per-corner tangent so an unchanged face keeps
                            // its original direction.
                            dt = SplitCorners(indices, length, copies, frames.Count, tangentChanges, k =>
                            {
                                var delta = shaped[k] - basis[k];
                                return new Vector3(delta.X, delta.Y, delta.Z);
                            }, baseTangents);
                        }
                        frames.Add(new SceneBlendFrame(label, occurrence, target, deltas, dn, dt, current));
                    }
                }
            }
            if (copies.Count == 0) return frames;
            var first = new int[length + copies.Count];
            for (int k = indices.Count - 1; k >= 0; k--) first[indices[k]] = k;
            int normalIndex = 0, tangentIndex = 0;
            Vector3[] Restore(IReadOnlyList<Vector3> source, int frame,
                List<(int Frame, int Corner, Vector3 Value)> changes, ref int cursor)
            {
                var result = Expand(source, length, copies);
                while (cursor < changes.Count && changes[cursor].Frame == frame)
                {
                    var change = changes[cursor++];
                    int vertex = indices[change.Corner];
                    if (first[vertex] == change.Corner) result[vertex] = change.Value;
                }
                return result;
            }
            for (int i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                frames[i] = new SceneBlendFrame(frame.Name, frame.NameOccurrence, frame.FrameWeight,
                    Expand(frame.DeltaVertices, length, copies),
                    Restore(frame.DeltaNormals, i, normalChanges, ref normalIndex),
                    frame.DeltaTangents.Count == 0 ? null : Restore(frame.DeltaTangents, i, tangentChanges, ref tangentIndex),
                    frame.Weight);
            }
            return frames;
        }

        static Vector3[] SplitCorners(List<int> indices, int length, List<int> copies, int frame,
            List<(int Frame, int Corner, Vector3 Value)> changes, Func<int, Vector3> cornerDelta,
            Vector4[]? baseTangents = null)
        {
            const float toleranceSquared = 2 * (1 - WeldDirectionDot);
            var representatives = new List<int>(Enumerable.Repeat(-1, length + copies.Count));
            var saved = new List<Vector3>(new Vector3[representatives.Count]);
            var splits = new Dictionary<int, List<int>>();
            Vector3 Direction(int k, Vector3 delta)
            {
                if (baseTangents == null) return delta;
                var t = baseTangents[k];
                return new Vector3(t.X, t.Y, t.Z) + delta;
            }
            bool Matches(int j, Vector3 direction) => Vector3.DistanceSquared(direction,
                Direction(representatives[j], saved[j])) <= toleranceSquared;
            for (int k = 0; k < indices.Count; k++)
            {
                int v = indices[k];
                var xyz = cornerDelta(k);
                if (representatives[v] < 0)
                {
                    representatives[v] = k;
                    saved[v] = xyz;
                    continue;
                }
                var direction = Direction(k, xyz);
                if (!Matches(v, direction))
                {
                    if (!splits.TryGetValue(v, out var variants))
                        splits.Add(v, variants = new List<int>());
                    int match = -1;
                    foreach (int variant in variants)
                        if (Matches(variant, direction)) { match = variant; break; }
                    if (match < 0)
                    {
                        match = saved.Count;
                        variants.Add(match);
                        representatives.Add(k);
                        saved.Add(xyz);
                        copies.Add(v);
                    }
                    indices[k] = v = match;
                }
                if (saved[v] != xyz) changes.Add((frame, k, xyz));
            }
            return saved.ToArray();
        }

        static Vector3[] NormalDeltas(Vector3[] positions, Vector3[] ns, int[] indices, int[] starts,
            Vector3[] deltas, int[]? groups, string weighting)
        {
            var points = new Vector3[positions.Length];
            for (int i = 0; i < points.Length; i++) points[i] = positions[i] + deltas[i];
            var sums = new Vector3[points.Length];
            var affected = new bool[points.Length];
            foreach (var (a, b, c, cross) in NormalCorners(points, indices, starts))
            {
                int group = groups?[a] ?? a;
                // Corner angles come from the rest mesh, face areas from the deformed frame.
                sums[group] += groups == null ? cross : WeightedNormal(positions, a, b, c, cross, weighting);
            }
            for (int f = 0; f + 1 < starts.Length; f++)
            {
                int start = starts[f], end = starts[f + 1];
                for (int k = start; k < end; k++)
                {
                    if (deltas[indices[k]] == Vector3.Zero) continue;
                    for (int j = start; j < end; j++) affected[groups?[indices[j]] ?? indices[j]] = true;
                    break;
                }
            }
            for (int i = 0; i < points.Length; i++)
            {
                int group = groups?[i] ?? i;
                points[i] = affected[group] && sums[group].LengthSquared() > 0
                    ? Vector3.Normalize(sums[group]) - ns[i] : Vector3.Zero;
            }
            return points;
        }
    }
}
