// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Unilacrum.AssetBundle
{
    /// <summary>Unity 6000.0.67f1, one prefab, embedded type trees.</summary>
    public static partial class PrefabBundleWriter
    {
        public static void Write(Stream output, SceneDocument scene, string bundleName,
            BundleTarget target, BundleCompression compression = BundleCompression.None) =>
            Write(output, scene, bundleName, target, compression, null);

        public static void Write(Stream output, SceneDocument scene, string bundleName,
            BundleTarget target, BundleCompression compression, AvatarProfile? avatar)
        {
            WriteCore(output, scene, bundleName, target, compression, avatar, Math.Min(Environment.ProcessorCount, 6));
        }

        internal static void WriteCore(Stream output, SceneDocument scene, string bundleName,
            BundleTarget target, BundleCompression compression, AvatarProfile? avatar, int workers)
        {
            const string suffix = ".prefab.unity3d";
            var stem = avatar != null && bundleName.EndsWith(suffix, StringComparison.Ordinal)
                ? bundleName.Substring(0, bundleName.Length - suffix.Length) : bundleName;
            if (!Regex.IsMatch(stem, @"\A[a-z0-9][a-z0-9_-]*\z"))
                throw new ArgumentException("Invalid bundle name.", nameof(bundleName));
            var plan = new PrefabPlan(scene, target, allowAvatarRoot: avatar != null);
            var root = scene.Roots.Single();
            var humanoid = root.HumanoidAvatar;
            var generic = root.GenericAvatar;
            ObjectSnapshot? rig = null;
            if ((humanoid != null || generic != null) && !root.Snapshots.TryGetValue("Animator.avatar", out rig))
                throw new InvalidDataException("Missing Animator.avatar snapshot for the root rig.");
            bool upload = avatar != null && avatar.ContainerId.Length != 0;
            bool androidTest = target == BundleTarget.Android && avatar?.TestMarker != null;
            if (target.IsMobile() && (root.Snapshots.ContainsKey("AvatarPacking") ||
                (avatar?.TestMarker != null && !androidTest)))
                throw new NotSupportedException("Unsupported mobile Local Test or Win64 packing report.");
            if (upload && (target == BundleTarget.StandaloneLinux64 ||
                bundleName != root.Name + suffix ||
                !root.Name.StartsWith("prefab-id-v1_" + avatar!.ContainerId + "_", StringComparison.Ordinal)))
                throw new InvalidDataException("Expected a captured prefab for the upload blueprint.");
            root.Snapshots.TryGetValue(BeaconShaderName, out var shader);
            bool diffuse = root.Snapshots.TryGetValue(DiffuseShaderName, out var diffuseShader);
            if (shader != null && (diffuse || plan.Materials.Count != 1 || plan.Textures.Count != 0))
                throw new NotSupportedException("The Beacon shader requires one untextured Win64 avatar material.");
            shader ??= diffuseShader;
            bool compiled = root.Snapshots.Keys.Any(k => k.StartsWith("AvatarMaterial.", StringComparison.Ordinal));
            bool mobile = target.IsMobile() && avatar != null && compiled && plan.Materials.Count != 0;
            if (androidTest && (!mobile || humanoid == null || rig == null ||
                !AvatarProfile.IsValidContainerId(avatar!.LocalTestId) ||
                !root.Name.StartsWith("prefab-id-v1_" + avatar.LocalTestId + "_", StringComparison.Ordinal) ||
                root.Snapshots.ContainsKey("PipelineManager")))
                throw new InvalidDataException("Expected a standalone Android Local Test Humanoid with a temporary ID.");
            if (target.IsMobile() && (shader != null || (compiled && !mobile)))
                throw new NotSupportedException($"Cannot use this shader profile for {target}.");
            bool minimal = false;
            if (upload)
            {
                // Projected mobile inputs may have no captured component order.
                // Check the actual component list when writing the root below.
                minimal = rig == null && !root.Snapshots.ContainsKey("Animator.avatar") &&
                    scene.Nodes.Count == 1 && root.MeshId.Length == 0 && plan.Meshes.Count == 0 && plan.Materials.Count == 0 &&
                    root.Snapshots.ContainsKey("Animator.settings") &&
                    (root.Snapshots.TryGetValue("GameObject.components", out var order)
                        ? order["m_Component"].Children.Count == 4 : target.IsMobile());
                if (!minimal && ((!mobile && rig == null) || !compiled || !scene.Nodes.Any(n => n.MeshId.Length > 0)))
                    throw new InvalidDataException("Expected a rig, geometry and compiled materials or a single minimal avatar root.");
            }
            if (compiled && shader != null)
                throw new InvalidDataException("Expected a single avatar shader profile.");
            // Local Test can load a geometry preview without an Animator Avatar.
            // The builtin shader fallback failed during unpacking in the Beacon comparison.
            if (avatar?.TestMarker != null && rig == null && !compiled && shader == null)
                throw new InvalidDataException("Local Test geometry preview requires an embedded shader.");
            if (!mobile && (compiled || shader != null) &&
                (target != BundleTarget.StandaloneWindows64 || avatar == null || plan.Materials.Count == 0))
                throw new NotSupportedException("Local Test shaders require a Win64 avatar with materials.");
            if (!Regex.IsMatch(root.Name, @"\A[A-Za-z0-9_-]+\z"))
                throw new ArgumentException("Expected a simple prefab name.");
            var nodes = scene.Nodes.OrderBy(n => plan.Nodes[n.Id].GameObject).ToArray();
            var children = scene.Nodes.ToLookup(n => n.ParentId);
            if (nodes.Any(n => n.StaticFlags != 0))
                throw new NotSupportedException("Static flags are unsupported.");
            var ids = plan.Nodes[root.Id];
            // Continue the plan's contiguous range. Some resources, such as a mesh
            // used only by an emitter, have no entry on a node's renderer.
            long first = plan.NextPath;
            var rootScripts = avatar?.Scripts ?? Array.Empty<AvatarProfile.Script>();
            int scriptCount = rootScripts.Length;
            var playback = plan.Playback;
            var layouts = plan.Components.Scripts.Concat(playback.Scripts).Distinct().ToArray();
            var scripts = rootScripts.Concat(layouts.Select(l => l.Identity)).ToArray();
            var scriptTrees = new TypeTree[scripts.Length];
            long behaviours = first + scripts.Length;
            long animator = behaviours + scriptCount;
            long rigId = rig == null ? 0 : animator + 1;
            long next = avatar == null ? first : animator + (rig == null ? 1 : 2);
            long shaderId = shader == null ? 0 : next++;
            var shaderIds = new Dictionary<string, long>();
            Dictionary<string, AndroidShader>? mobileShaders = null;
            if (compiled)
            {
                foreach (string material in plan.Materials.Keys)
                {
                    string key = CapturedShaderKey(root, material);
                    if (!shaderIds.ContainsKey(key)) shaderIds.Add(key, next++);
                }
                if (mobile)
                {
                    mobileShaders = AndroidShader.Plan(root.Snapshots, shaderIds.Keys);
                    foreach (var key in mobileShaders.Keys)
                        if (!shaderIds.ContainsKey(key)) shaderIds.Add(key, next++);
                }
                else
                    foreach (string key in ShaderDependencies(root.Snapshots, shaderIds.Keys))
                        shaderIds.Add(key, next++);
            }
            int localCount = checked((int)(next - plan.BundleId - 1));
            int preloadCount = checked(localCount + plan.DefaultMeshIds.Count);
            var packedIds = upload && avatar!.BlueprintId.Length != 0 &&
                root.Snapshots.TryGetValue("AvatarPacking", out var packing) && packing["name"].GetValue<string>() == root.Name
                ? AvatarPathIds.Map(packing, plan, nodes, root.Id, scripts, animator, rigId, shaderIds) : null;
            using var data = new MemoryStream();
            using var body = new RecordWriter(data, avatar != null, packedIds);
            if (avatar?.TestMarker != null && !upload) body.EncodeLocalShader = avatar.EncodeLocalShader;
            var records = new List<RecordInfo>();

            // These are temporary type indices. AvatarLayout assigns the
            // serialized indices once the final payload order is known.
            var classes = new List<(int Id, short Script)>();
            var descriptor = avatar == null ? null : AvatarScriptData.Descriptor(avatar, root, playback);
            var pipeline = avatar == null ? null : AvatarScriptData.Pipeline(avatar, root);
            AvatarScriptData? RootScript(short index) => index switch { 0 => descriptor, 1 => pipeline, _ => null };
            int TypeIndex(int classId, short script)
            {
                var type = (classId, script);
                int index = classes.IndexOf(type);
                if (index >= 0) return index;
                classes.Add(type);
                return classes.Count - 1;
            }

            void Record(long path, int classId, Action encode, short script = -1)
            {
                Align(body, 16);
                long offset = data.Position;
                encode();
                records.Add(new RecordInfo(path, TypeIndex(classId, script), offset, checked((int)(data.Position - offset))));
            }

            // AvatarLayout orders records independently of their backing storage.
            // Reserve indices serially and encode read-only assets in private buffers.
            bool local = workers > 1 && avatar?.TestMarker != null && target == BundleTarget.StandaloneWindows64 &&
                compression == BundleCompression.None;
            var pending = new List<(int Index, Action<RecordWriter> Encode)>();
            void Independent(long path, int classId, Action<RecordWriter> encode)
            {
                if (!local)
                {
                    Record(path, classId, () => encode(body));
                    return;
                }
                pending.Add((records.Count, encode));
                records.Add(new RecordInfo(path, TypeIndex(classId, -1), 0, 0));
            }

            Record(plan.BundleId, 142, () =>
            {
                Text(body, bundleName);
                body.Write(preloadCount);
                foreach (long path in plan.DefaultMeshIds) Reference(body, new PlayerReference(path, 1));
                body.WriteLocalPreloads(plan.BundleId + 1, localCount);
                body.Write(1); // Container
                Text(body, $"assets/{root.Name.ToLowerInvariant()}.prefab");
                body.Write(0);
                body.Write(preloadCount);
                Reference(body, ids.GameObject);
                body.Write(0L); // Empty main asset range
                Reference(body, 0);
                body.Write(1); // Runtime compatibility
                Text(body, bundleName);
                body.Write(0); // Dependencies
                body.Write(0); // Streamed scene flag and padding
                body.Write(0); // Explicit data layout
                body.Write(7); // Path flags
                body.Write(0);
            });
            if (avatar != null)
            {
                var assemblyNames = new Dictionary<string, string>(StringComparer.Ordinal);
                var observations = root.Snapshots.Values.Where(s => s.Key is "AvatarDescriptor" or "PipelineManager")
                    .Concat(plan.Components.All.Where(c => c.Layout.Managed).Select(c => c.Snapshot))
                    .Concat(playback.All.Where(a => a.Script != null).Select(a => a.Data));
                foreach (var snapshot in observations)
                {
                    if (snapshot.MonoScriptAssemblyName.Length == 0) continue;
                    if (assemblyNames.TryGetValue(snapshot.AssemblyName, out var previous) &&
                        previous != snapshot.MonoScriptAssemblyName)
                        throw new InvalidDataException($"Conflicting MonoScript names for {snapshot.AssemblyName}.");
                    assemblyNames[snapshot.AssemblyName] = snapshot.MonoScriptAssemblyName;
                }

                void AddScript(short index, AvatarProfile.Script script)
                {
                    assemblyNames.TryGetValue(script.Assembly, out var assemblyName);
                    var fields = index < scriptCount ? RootScript(index)?.Fields : layouts[index - scriptCount].Fields;
                    Record(first + index, 115, () =>
                        scriptTrees[index] = WriteMonoScript(body, script, assemblyName, fields));
                    if (index >= scriptCount) return;
                    Record(behaviours + index, 114, () =>
                    {
                        Reference(body, ids.GameObject);
                        var data = RootScript(index);
                        body.Write(data?.Enabled == false ? 0 : 1);
                        Reference(body, first + index);
                        Text(body, "");
                        data?.Write(body, plan);
                    }, index);
                }
                for (short i = 0; i < scripts.Length; i++) AddScript(i, scripts[i]);
                if (rig != null)
                    Record(rigId, 90, () => TypeTree.WriteRig(body, rig, humanoid));
                foreach (var child in nodes)
                    if (plan.Components.ChildRigs.TryGetValue(child.Id, out long childRig))
                        Record(childRig, 90, () => TypeTree.WriteRig(body, child.Snapshots["Animator.avatar"], child.HumanoidAvatar));
                Record(animator, 95, () =>
                {
                    root.Snapshots.TryGetValue("Animator.settings", out var settings);
                    if (settings != null && settings.TypeName != "Animator")
                        throw new InvalidDataException("Invalid Animator settings.");
                    bool Flag(string name, bool fallback = false) => settings?[name].GetValue<bool>() ?? fallback;
                    int Mode(string name, int fallback) => settings == null ? fallback : CapturedInt(settings[name]);
                    Reference(body, ids.GameObject);
                    body.Write(Flag("m_Enabled", true) ? 1 : 0);
                    Reference(body, rigId);
                    Reference(body, playback.Settings is { } layers ?
                        playback.Link(layers["controller"], "RuntimeAnimatorController") : 0);
                    body.Write(Mode("m_CullingMode", (humanoid?.CullUpdateTransforms ?? generic?.CullUpdateTransforms ?? false) ? 1 : 0));
                    body.Write(Mode("m_UpdateMode", 0));
                    body.Write(Flag("m_ApplyRootMotion"));
                    body.Write(Flag("m_LinearVelocityBlending"));
                    body.Write(Flag("m_StabilizeFeet"));
                    body.Write(Flag("m_AnimatePhysics"));
                    body.Write(Flag("m_HasTransformHierarchy", true));
                    body.Write(Flag("m_AllowConstantClipSamplingOptimization", true));
                    body.Write(Flag("m_KeepAnimatorStateOnDisable"));
                    body.Write(Flag("m_WriteDefaultValuesOnDisable"));
                });
            }
            long Script(string name)
            {
                int index = Array.FindIndex(scripts, script => script.Namespace + "." + script.Name == name);
                if (index < 0) throw new InvalidDataException($"Missing animation target script {name}.");
                return first + index;
            }
            foreach (var asset in playback.All)
            {
                short index = asset.Script == null ? (short)-1 :
                    checked((short)(scriptCount + Array.IndexOf(layouts, asset.Script)));
                if (asset.ClassId == 74)
                {
                    Independent(asset.Path, 74, w => AnimationWriter.Clip(w, asset.Data, Script, plan.Materials));
                    continue;
                }
                Record(asset.Path, asset.ClassId, () =>
                {
                    switch (asset.ClassId)
                    {
                        case 91: AnimationWriter.Controller(body, asset.Data, playback); break;
                        case 319: AnimationWriter.Mask(body, asset.Data); break;
                        case 114:
                            Reference(body, 0);
                            body.Write(asset.Data["m_Enabled"].GetValue<bool>() ? 1 : 0);
                            Reference(body, first + index);
                            Text(body, asset.ScriptName ?? asset.Data.TypeName);
                            asset.Script!.Encode(body, asset.Data, field => field.TypeName switch
                            {
                                "PPtr<$AudioSource>" or "PPtr<$AudioClip>" => plan.Components.Resolve(plan, field),
                                "PPtr<$Texture2D>" => field.GetValue<string>() is { Length: > 0 } icon ? plan.Textures[icon] : 0,
                                "PPtr<$VRCExpressionsMenu>" => playback.Link(field, "$VRCExpressionsMenu"),
                                "PPtr<$VRCExpressionParameters>" => playback.Link(field, "$VRCExpressionParameters"),
                                _ => throw new InvalidDataException($"Invalid asset reference at {field.Name}.")
                            }, hasScriptName: asset.ScriptName != null);
                            break;
                    }
                }, index);
            }
            foreach (var component in plan.Components.All)
            {
                var layout = component.Layout;
                short index = layout.Managed ? checked((short)(scriptCount + Array.IndexOf(layouts, layout))) : (short)-1;
                Record(component.Path, layout.ClassId, () =>
                {
                    Reference(body, component.Owner);
                    if (layout.Managed)
                    {
                        body.Write(component.Enabled ? 1 : 0);
                        Reference(body, first + index);
                        Text(body, "");
                    }
                    layout.Encode(body, component.Snapshot, plan.ComponentReference);
                }, index);
            }
            foreach (var anchor in plan.Components.Anchors.Values)
            {
                Record(anchor.GameObject, 1, () => anchor.WriteObject(body));
                Record(anchor.Transform, 4, () => anchor.WriteTransform(body));
            }
            var meshes = scene.Meshes;
            var vertexInputs = compiled ? MeshVertexInputs(root, plan) : null;
            void RecordMesh(long path, SceneMesh mesh, SceneDeformation? skin = null)
            {
                ObjectSnapshot? settings = null;
                if (avatar != null) root.Snapshots.TryGetValue("AvatarMesh." + mesh.Id, out settings);
                bool componentMesh = plan.ComponentMeshes.TryGetValue(mesh.Id, out var used) && used == path;
                int inputs = !componentMesh && vertexInputs != null && vertexInputs.TryGetValue(path, out int usedInputs)
                    ? usedInputs : -1;
                Independent(path, 43, w => Mesh(w, mesh, skin, settings, componentMesh, inputs));
            }
            foreach (var node in nodes)
            {
                var item = plan.Nodes[node.Id];
                Record(item.GameObject, 1, () =>
                {
                    var components = new List<(string Key, long Path)> { ("Transform", item.Transform) };
                    void Add(string key, long path)
                    {
                        if (path != 0) components.Add((key, path));
                    }
                    Add("MeshFilter", item.MeshFilter);
                    Add("MeshRenderer", item.MeshRenderer);
                    Add("MeshCollider", item.MeshCollider);
                    Add("SkinnedMeshRenderer", item.SkinnedMeshRenderer);
                    Add("Camera", item.Camera);
                    Add("Light", item.Light);
                    bool attach = avatar != null && item == ids;
                    if (attach)
                    {
                        Add("Animator", animator);
                        Add("PipelineManager", behaviours + 1);
                        Add("AvatarDescriptor", behaviours);
                    }
                    foreach (var component in plan.Components.ByOwner[item.GameObject])
                        Add(component.Snapshot.Key, component.Path);
                    if (minimal && components.Count != 4)
                        throw new InvalidDataException("Expected only Transform, Animator, PipelineManager and AvatarDescriptor.");
                    bool marker = attach && scriptCount == 3;
                    body.Write(components.Count + (marker ? 1 : 0));
                    if (avatar != null && node.Snapshots.TryGetValue("GameObject.components", out var order))
                        foreach (long path in ComponentPlan.Order(order, components)) Reference(body, path);
                    else
                        foreach (var component in components) Reference(body, component.Path);
                    if (marker) Reference(body, behaviours + 2); // appended by Local Test
                    body.Write(node.Layer);
                    Text(body, node.Name);
                    body.Write((ushort)(node.Tag switch
                    {
                        "Untagged" => 0,
                        "Respawn" => 1,
                        "Finish" => 2,
                        "MainCamera" => 5,
                        "Player" => 6,
                        "GameController" => 7,
                        _ => throw new NotSupportedException("Unsupported tag " + node.Tag)
                    }));
                    body.Write(node.Active);
                });
                Record(item.Transform, 4, () =>
                {
                    Reference(body, item.GameObject);
                    var q = node.LocalRotation;
                    body.Write(q.X); body.Write(q.Y); body.Write(q.Z); body.Write(q.W);
                    Vector(body, node.LocalPosition);
                    Vector(body, node.LocalScale);
                    var nested = children[node.Id];
                    body.Write(nested.Count());
                    foreach (var child in nested) Reference(body, plan.Nodes[child.Id].Transform);
                    Reference(body, item.ParentTransform);
                });
                if (item.MeshFilter != 0)
                    Record(item.MeshFilter, 33, () =>
                    {
                        Reference(body, item.GameObject);
                        Reference(body, item.FilterReference);
                    });
                if (node.Deformation is { StaticMeshBounds: null } skin)
                {
                    var geometry = meshes[node.MeshId];
                    Record(item.SkinnedMeshRenderer, 137, () => SkinnedRenderer(body, item, node, skin, plan, geometry));
                    if (item.MeshReference.File == 0) RecordMesh(item.Mesh, geometry, skin);
                }
                else if (item.Mesh != 0)
                {
                    Record(item.MeshRenderer, 23, () => Renderer(body, item, node, plan));
                    if (node.Deformation is { } shapes)
                        RecordMesh(item.Mesh, meshes[node.MeshId], shapes);
                }
                if (item.MeshCollider != 0)
                    Record(item.MeshCollider, 64, () => Collider(body, item));
                if (node.Camera is { } camera)
                    Record(item.Camera, 20, () => Camera(body, item.GameObject, camera));
                if (node.Light is { } light)
                    Record(item.Light, 108, () => Light(body, item.GameObject, light));
            }
            var materials = scene.Materials;
            foreach (var pair in plan.Meshes)
                RecordMesh(pair.Value, meshes[pair.Key]);
            foreach (var pair in plan.Materials)
                Record(pair.Value, 21, () =>
                {
                    if (compiled)
                        CapturedMaterial(body, materials[pair.Key], plan, root.Snapshots["AvatarMaterial." + pair.Key],
                            shaderIds[CapturedShaderKey(root, pair.Key)]);
                    else
                    {
                        root.Snapshots.TryGetValue("AvatarMaterialSettings." + pair.Key, out var settings);
                        Material(body, materials[pair.Key], plan, shaderId, diffuse, settings);
                    }
                });
            if (shader != null)
                Record(shaderId, 48, () =>
                {
                    if (!shader.Fields.Any(f => f.Name == "passes"))
                        AvatarShader(body, shader); // Legacy snapshots contain only the two programs.
                    else
                    {
                        if (shader.TypeName != "Shader" || shader["name"].GetValue<string>() != shader.Key)
                            throw new InvalidDataException("Invalid standalone shader.");
                        CapturedShader(body, shader, root.Snapshots, shaderIds);
                    }
                });
            foreach (var pair in shaderIds)
                Independent(pair.Value, 48, w => CapturedShader(w, root.Snapshots[pair.Key], root.Snapshots, shaderIds,
                    mobileShaders?[pair.Key], target == BundleTarget.iOS
                        ? avatar!.MetalPrograms.TryGetValue(pair.Key, out var stages) ? stages
                            : throw new InvalidDataException("Missing compiled iOS Metal programs.")
                        : null));
            if (pending.Count != 0)
            {
                var results = new RecordInfo[pending.Count];
                var failures = new System.Runtime.ExceptionServices.ExceptionDispatchInfo?[pending.Count];
                Parallel.For(0, pending.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
                {
                    try
                    {
                        var job = pending[i];
                        var record = records[job.Index];
                        using var buffer = new MemoryStream();
                        using var writer = new RecordWriter(buffer, true, packedIds) { EncodeLocalShader = body.EncodeLocalShader };
                        job.Encode(writer);
                        var bytes = buffer.GetBuffer();
                        int size = checked((int)buffer.Length);
                        results[i] = new RecordInfo(record.Path, record.Type, 0, size, dest => dest.Write(bytes, 0, size));
                    }
                    catch (Exception error)
                    {
                        failures[i] = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                    }
                });
                // Retain the original diagnostic and deterministic priority among workers.
                for (int i = 0; i < pending.Count; i++)
                {
                    failures[i]?.Throw();
                    records[pending[i].Index] = results[i];
                }
            }
            var images = scene.Textures;
            // Reserve pixel payloads together to avoid growing and copying the
            // entire record buffer once per large texture.
            var packedTextures = PackTextures(plan, images, root, avatar);
            bool streamPixels = local && packedTextures == null;
            long pixels = streamPixels ? 0 : plan.Textures.Keys.Sum(id =>
                (long)(packedTextures?[id].Data?.Length ?? images[id].Rgba32.Length));
            if (pixels >= 1024 * 1024)
            {
                long estimate = data.Length + pixels + 512L * plan.Textures.Count + 65536;
                if (estimate > data.Capacity && estimate <= int.MaxValue) data.Capacity = (int)estimate;
            }
            foreach (var pair in plan.Textures)
            {
                ObjectSnapshot? settings = null;
                if (avatar != null || target.IsMobile()) root.Snapshots.TryGetValue("AvatarTexture." + pair.Key, out settings);
                if (streamPixels)
                {
                    // Raw RGBA mip chains are immutable and four-byte aligned.
                    // Keep just the header and trailer in the record buffer.
                    var image = images[pair.Key];
                    Align(body, 16);
                    int begin = checked((int)data.Position);
                    int split = Texture(body, image, settings, default, deferPixels: true);
                    int end = checked((int)data.Position);
                    int size = checked(end - begin + image.Rgba32.Length);
                    records.Add(new RecordInfo(pair.Value, TypeIndex(28, -1), begin, size, dest =>
                    {
                        var bytes = data.GetBuffer();
                        dest.Write(bytes, begin, split - begin);
                        dest.Write(image.Rgba32);
                        dest.Write(bytes, split, end - split);
                    }));
                    continue;
                }
                Record(pair.Value, settings?.TypeName == "Cubemap" ? 89 : 28, () =>
                    Texture(body, images[pair.Key], settings, packedTextures?[pair.Key] ?? default));
            }
            foreach (var surface in plan.RenderTargets.Values)
                Record(surface.Path, 84, () => surface.Write(body));
            var archiveId = UnityFsWriter.ArchiveId(bundleName);
            using var resources = new MemoryStream();
            using var audio = new BinaryWriter(resources, Encoding.UTF8, true);
            foreach (var clip in plan.Audio.Values.OrderBy(c => body.PathId(c.Path)))
                Record(clip.Path, 83, () => clip.Write(body, audio, archiveId));
            records.Sort((a, b) => a.Path.CompareTo(b.Path));
            if (records.Count != localCount + 1 || records.Where((r, i) => r.Path != plan.BundleId + i).Any())
                throw new InvalidDataException("Prefab records do not match the planned preload range.");
            // The object table is sorted by the signed on-disk ID, independently of data offsets.
            if (avatar != null)
                records.Sort((a, b) => body.PathId(a.Path).CompareTo(body.PathId(b.Path)));
            else Align(body, 16);
            var (length, writeFile) = SerializedFile(plan, classes, records, body, first, scriptTrees,
                body.UsesBuiltinTextures || shader == null && !compiled && plan.Materials.Count != 0);
            // Check the generated payload before compression. The SDK's last build
            // report describes a different bundle.
            long limit = target == BundleTarget.Android ? 40 : 500;
            if ((upload || androidTest) && (long)length + resources.Length > limit * 1024 * 1024)
                throw new InvalidDataException($"Uncompressed avatar exceeds the {limit} MiB size limit for {target}.");
            var audioData = resources.GetBuffer().AsMemory(0, checked((int)resources.Length));
            if (compression == BundleCompression.None)
                UnityFsWriter.WriteUncompressed(output, archiveId, length, writeFile, audioData);
            else
            {
                using var file = new MemoryStream(length);
                writeFile(file);
                UnityFsWriter.Write(output, archiveId, file.GetBuffer().AsMemory(0, length), compression, audioData);
            }
        }

        // Use the same spelling for the hash prefix and m_AssemblyName. Legacy
        // captures only have the assembly filename, including its extension.
        internal static TypeTree WriteMonoScript(BinaryWriter body, AvatarProfile.Script script,
            string? capturedAssemblyName, TypeTree.PlayerField[]? fields)
        {
            string assemblyName = string.IsNullOrEmpty(capturedAssemblyName) ? script.Assembly : capturedAssemblyName;
            var tree = TypeTree.CreateScript(script, assemblyName, fields);
            Text(body, script.Name);
            body.Write(0); // m_ExecutionOrder
            body.Write(tree.TypeHash); // m_PropertiesHash
            Text(body, script.Name);
            Text(body, script.Namespace);
            Text(body, assemblyName);
            return tree;
        }

        // Keep planning IDs dense. Only local references and the two metadata tables
        // use the serialized ID. External PPtrs retain their original IDs.
        internal sealed class RecordWriter : BinaryWriter
        {
            internal Func<byte[], ReadOnlyMemory<byte>>? EncodeLocalShader;
            internal bool UsesBuiltinTextures;
            internal readonly MemoryStream Data;
            readonly bool avatar;
            readonly IReadOnlyDictionary<long, long>? packedIds;

            internal RecordWriter(MemoryStream data, bool avatar, IReadOnlyDictionary<long, long>? packedIds = null)
                : base(data, Encoding.UTF8, true) => (Data, this.avatar, this.packedIds) = (data, avatar, packedIds);

            internal void WriteLocalPreloads(long first, int count)
            {
                if (!avatar)
                {
                    for (int i = 0; i < count; i++) Reference(this, first + i);
                    return;
                }
                var ids = new long[count];
                for (int i = 0; i < count; i++) ids[i] = PathId(first + i);
                Array.Sort(ids);
                for (int i = 0; i < ids.Length; i++)
                    if (ids[i] is 0 or 1 || i != 0 && ids[i - 1] == ids[i])
                        throw new InvalidDataException("Reserved or colliding avatar PathID.");
                foreach (long id in ids)
                {
                    Write(0); // Local file. The ID has already been mapped.
                    Write(id);
                }
            }

            internal long PathId(long path)
            {
                if (!avatar || path == 0 || path == 1) return path;
                if (packedIds != null && packedIds.TryGetValue(path, out long packed)) return packed;
                // Fallback for local tests and inputs without a confirmed build ID.
                // SplitMix64 finalizer. Odd multiplication and xor shifts permute all
                // 64-bit values and fix zero. Skip one to reserve the bundle itself.
                static ulong Mix(ulong x)
                {
                    unchecked
                    {
                        x = (x ^ (x >> 30)) * 0xbf58476d1ce4e5b9UL;
                        x = (x ^ (x >> 27)) * 0x94d049bb133111ebUL;
                        return x ^ (x >> 31);
                    }
                }
                ulong id = Mix(unchecked((ulong)path));
                return unchecked((long)(id == 1 ? Mix(1) : id));
            }
        }

        internal readonly struct RecordInfo
        {
            public readonly long Path, Offset;
            public readonly int Type, Size;

            internal readonly Action<Stream>? Emit;
            public RecordInfo(long path, int type, long offset, int size, Action<Stream>? emit = null)
                => (Path, Type, Offset, Size, Emit) = (path, type, offset, size, emit);
        }

        // The object table is already sorted by signed PathID. In the payload
        // MonoScripts come first, preserving PathID order in both groups.
        // Type indices follow first use in that payload, script indices follow
        // the MonoScripts, and neither changes the actual object references.
        internal sealed class AvatarLayout
        {
            internal readonly int[] Order, Types, TypeIndices, Scripts;
            internal readonly short[] ScriptIndices;
            internal readonly long[] Offsets;

            internal AvatarLayout(IReadOnlyList<RecordInfo> records, IReadOnlyList<(int Id, short Script)> classes,
                long firstScript, int scriptCount)
            {
                Order = new int[records.Count];
                Offsets = new long[records.Count];
                Types = new int[classes.Count];
                TypeIndices = new int[classes.Count];
                Array.Fill(TypeIndices, -1);
                Scripts = new int[scriptCount];
                ScriptIndices = new short[scriptCount];
                int script = 0, other = scriptCount;
                for (int i = 0; i < records.Count; i++)
                {
                    var record = records[i];
                    if (classes[record.Type].Id != 115)
                    {
                        Order[other++] = i;
                        continue;
                    }
                    int original = checked((int)(record.Path - firstScript));
                    Scripts[script] = original;
                    ScriptIndices[original] = checked((short)script);
                    Order[script++] = i;
                }
                int type = 0;
                long end = 0;
                foreach (int i in Order)
                {
                    var record = records[i];
                    Offsets[i] = (end + 15) & ~15L;
                    end = Offsets[i] + record.Size;
                    if (TypeIndices[record.Type] >= 0) continue;
                    TypeIndices[record.Type] = type;
                    Types[type++] = record.Type;
                }
            }
        }

        static (int Length, Action<Stream> Write) SerializedFile(PrefabPlan plan, List<(int Id, short Script)> classes,
            List<RecordInfo> records, RecordWriter body, long firstScript, TypeTree[] scriptTrees, bool builtins)
        {
            using var file = new MemoryStream();
            using var writer = new BinaryWriter(file, Encoding.UTF8, true);
            const int header = 48;
            writer.Write(new byte[header]);
            writer.Write(Encoding.ASCII.GetBytes(plan.UnityVersion + "\0"));
            writer.Write(plan.Target.PlatformId());
            writer.Write(true); // Embedded type trees
            var layout = plan.IsAvatar ? new AvatarLayout(records, classes, firstScript, scriptTrees.Length) : null;
            writer.Write(classes.Count);
            for (int i = 0; i < classes.Count; i++)
            {
                var (classId, script) = classes[layout?.Types[i] ?? i];
                writer.Write(classId);
                writer.Write(false);
                writer.Write(script < 0 || layout == null ? script : layout.ScriptIndices[script]);
                var tree = classId == 114 ? scriptTrees[script] : TypeTree.Create(classId, commonStrings: plan.IsAvatar);
                if (classId == 114) writer.Write(tree.ScriptId);
                writer.Write(tree.TypeHash);
                tree.Write(writer);
            }
            writer.Write(records.Count);
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                Align(writer, 4);
                writer.Write(body.PathId(record.Path));
                writer.Write(layout?.Offsets[i] ?? record.Offset);
                writer.Write(record.Size);
                writer.Write(layout?.TypeIndices[record.Type] ?? record.Type);
            }
            writer.Write(scriptTrees.Length);
            for (int i = 0; i < scriptTrees.Length; i++)
            {
                writer.Write(0);
                Align(writer, 4);
                writer.Write(body.PathId(firstScript + (layout?.Scripts[i] ?? i)));
            }
            bool defaultResources = plan.DefaultMeshIds.Count != 0;
            writer.Write((defaultResources ? 1 : 0) + (builtins ? 1 : 0));
            if (defaultResources)
            {
                writer.Write((byte)0);
                var guid = new byte[16];
                guid[8] = 0x0e;
                writer.Write(guid);
                writer.Write(0);
                writer.Write(Encoding.ASCII.GetBytes("Library/unity default resources\0"));
            }
            if (builtins)
            {
                writer.Write((byte)0);
                writer.Write(new byte[16]);
                writer.Write(0);
                writer.Write(Encoding.ASCII.GetBytes("Resources/unity_builtin_extra\0"));
            }
            writer.Write(0); // Referenced types
            writer.Write((byte)0); // User information
            int metadataLength = checked((int)file.Position - header);
            Align(writer, 16);
            long start = file.Position;
            long payload = body.Data.Length;
            if (layout != null)
            {
                int last = layout.Order[layout.Order.Length - 1];
                payload = layout.Offsets[last] + records[last].Size;
            }
            int length = checked((int)(start + payload));
            var bytes = file.GetBuffer();
            // SerializedFile v22 extended header is big-endian, metadata and records are little-endian.
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), 22);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), metadataLength);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(24), length);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(32), start);
            // The metadata buffer survives disposal of its MemoryStream.
            // Emit records in layout order, including only inter-record padding.
            void Write(Stream destination)
            {
                destination.Write(bytes, 0, (int)start);
                if (layout == null) { body.Data.WriteTo(destination); return; }
                var buffer = body.Data.GetBuffer();
                var padding = new byte[16];
                long position = 0;
                foreach (int i in layout.Order)
                {
                    int gap = checked((int)(layout.Offsets[i] - position));
                    if (gap != 0) destination.Write(padding, 0, gap);
                    var record = records[i];
                    if (record.Emit != null) record.Emit(destination);
                    else destination.Write(buffer, checked((int)record.Offset), record.Size);
                    position = layout.Offsets[i] + record.Size;
                }
            }
            return (length, Write);
        }

        static int CapturedInt(SnapshotField field) => field.Value is long n && n >= int.MinValue && n <= int.MaxValue
            ? (int)n : throw new InvalidDataException($"Invalid integer at {field.Name}.");

        static float CapturedFloat(SnapshotField field, string? parent = null)
        {
            float value = field.GetValue<float>();
            if (float.IsFinite(value)) return value;
            string path = parent == null ? field.Name : parent + "." + field.Name;
            throw new InvalidDataException($"Non-finite {path}.");
        }

        internal static void Reference(BinaryWriter w, PlayerReference reference)
        {
            w.Write(reference.File);
            w.Write(reference.File == 0 && w is RecordWriter body ? body.PathId(reference.Path) : reference.Path);
        }

        static void Vector(BinaryWriter w, Vector3 v)
        {
            w.Write(v.X); w.Write(v.Y); w.Write(v.Z);
        }

        internal static void Text(BinaryWriter w, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            w.Write(bytes.Length);
            w.Write(bytes);
            Align(w, 4);
        }

        internal static void Align(BinaryWriter w, int boundary)
        {
            while (w.BaseStream.Position % boundary != 0) w.Write((byte)0);
        }
    }
}
