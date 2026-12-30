// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Globalization;
using Unilacrum.AssetBundle;
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

// Only the object graph reachable from the prefab is imported. In particular,
// old state machines can remain in a .controller after a layer was deleted.
internal sealed partial class AvatarPlayback(string assets, IReadOnlyDictionary<string, string> files,
    Func<string, string> resolve, Func<V, string> texture, Func<V, string> material)
{
    readonly record struct Id(string Guid, long Local);
    sealed record Entry(Id Id, string Type, V Fields)
    {
        internal ClipProjection? Projection { get; init; }
    }
    readonly Dictionary<string, Dictionary<long, Entry>> documents = new();
    readonly Dictionary<Id, (string Key, string Type)> keys = new();
    readonly Dictionary<long, (string Type, string Key)> local = new();
    readonly Dictionary<Id, bool> looping = new();
    SceneNode root = null!;
    int depth;

    static V? Field(V v, string name) => v.Values(name).SingleOrDefault();
    static IEnumerable<V> List(V v, string name) => Field(v, name)?.Items ?? [];
    static string Str(V v, string name, string fallback = "") => Field(v, name)?.Scalar ?? fallback;
    static int Int(V v, string name, int fallback = 0) =>
        Field(v, name) is { } n ? int.Parse(n.Scalar, CultureInfo.InvariantCulture) : fallback;
    static float Real(string value) => value switch
    {
        ".nan" or ".NaN" or ".NAN" => float.NaN,
        ".inf" or "+.inf" => float.PositiveInfinity, "-.inf" => float.NegativeInfinity,
        _ => float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture)
    };
    static float Num(V v, string name, float fallback = 0) => Field(v, name) is { } n ? Real(n.Scalar) : fallback;
    static bool Bool(V v, string name, bool fallback = false) => Field(v, name)?.Scalar switch
    {
        null => fallback, "1" or "true" => true, "0" or "false" => false,
        _ => throw new InvalidDataException($"Expected a boolean at {name}.")
    };
    static Id Pointer(V? ptr, string owner = "") => ptr == null ? default :
        new(Str(ptr, "guid", owner).ToLowerInvariant(), long.Parse(ptr["fileID"].Scalar, CultureInfo.InvariantCulture));

    static F Number(string name, int value) => F.Scalar(name, "int", value);
    static F Float(string name, float value) => F.Scalar(name, "float", value);
    static F Text(string name, string value) => F.Scalar(name, "string", value);
    static F Flag(string name, bool value) => F.Scalar(name, "bool", value);
    static F Items(string name, string element, IEnumerable<F> items) => F.Group(name, "vector", items, element);
    static F Row(string type, params F[] fields) => F.Group("data", type, fields);
    static F Ref(string name, string type, string key) => F.Reference(name, $"PPtr<{type}>", key);

    string ScriptIssue(Id source) => source.Local == 0 ? "null script" :
        files.ContainsKey(source.Guid) ? "unrecognized script" : "script outside the asset index";

    // MonoScript references reported by AssetDatabase.TryGetGUIDAndLocalFileIdentifier
    // on the SDK types. Resolve GUIDs via .meta only. No assemblies are loaded.
    string? Script(V? ptr)
    {
        var id = Pointer(ptr);
        if (id.Local == 0 || !files.TryGetValue(id.Guid, out var path)) return null;
        return (Path.GetFileName(path), id.Local) switch
        {
            ("VRC.SDK3.Dynamics.PhysBone.dll", 1661641543) => "VRCPhysBone",
            ("VRC.SDK3.Dynamics.PhysBone.dll", -1631200402) => "VRCPhysBoneCollider",
            ("VRCSDK3A.dll", 542108242) => "VRCAvatarDescriptor",
            ("VRCSDK3A.dll", 120943834) => "VRCStation",
            ("VRCSDK3A.dll", -646210727) => "VRCAnimatorTrackingControl",
            ("VRCSDK3A.dll", -1936262289) => "VRCAnimatorLayerControl",
            ("VRCSDK3A.dll", -453519674) => "VRCAnimatorLocomotionControl",
            ("VRCSDK3A.dll", 141706016) => "VRCAnimatorTemporaryPoseSpace",
            ("VRCSDK3A.dll", 1852460640) => "VRCPlayableLayerControl",
            ("VRCSDK3A.dll", -706344726) => "VRCAvatarParameterDriver",
            ("VRCSDK3A.dll", -340790334) => "VRCExpressionsMenu",
            ("VRCSDK3A.dll", -1506855854) => "VRCExpressionParameters",
            _ => null
        };
    }

    internal int Import(SceneDocument source, SceneDocument scene)
    {
        var nodes = scene.Nodes.ToDictionary(n => n.Id);
        root = scene.Roots.Single();
        var scripts = new List<(SceneNode Owner, string Key, string Type, V Fields)>();
        int omitted = 0, instance = 0;
        Id controller = default;
        // Assign keys before decoding fields. Multiple colliders can share a
        // transform, and references can run both ways between bones and colliders.
        foreach (var original in source.Validate())
        {
            var node = nodes[original.Id];
            var parts = original.Id.Split(':');
            local.Add(long.Parse(parts[1], CultureInfo.InvariantCulture), ("GameObject", node.Id));
            local.Add(long.Parse(parts[2], CultureInfo.InvariantCulture), ("Transform", node.Id));
            foreach (var component in original.Components)
            {
                var fields = component.Properties;
                if (component.ClassId == 137) local.Add(component.FileId, ("SkinnedMeshRenderer", node.Id));
                if (component.ClassId == 95 && node == root)
                {
                    controller = Pointer(Field(fields, "m_Controller"));
                    root.AddSnapshot(AnimatorSettings(fields));
                }
                if (component.ClassId != 114) continue;
                string? type = Script(Field(fields, "m_Script"));
                if (type is "VRCPhysBone" or "VRCPhysBoneCollider" or "VRCStation")
                {
                    string key = $"AvatarComponent.{instance++}";
                    if (type != "VRCStation") local.Add(component.FileId, (type + "Base", key));
                    scripts.Add((node, key, type, fields));
                }
                else if (type == "VRCAvatarDescriptor" && node == root)
                    scripts.Add((node, "AvatarDescriptor", type, fields));
                else
                {
                    if (Field(fields, "VisemeSkinnedMesh") != null || Field(fields, "ignoreOtherPhysBones") != null ||
                        Field(fields, "bonesAsSpheres") != null)
                        throw new InvalidDataException("Could not resolve an avatar script. Check the installed SDK .meta files.");
                    omitted++;
                }
            }
        }
        foreach (var (node, key, type, fields) in scripts)
        {
            var script = AvatarScriptBuilder.Build(key, type, fields, Link);
            if (type == "VRCAvatarDescriptor")
                script = NetworkIds(script, scripts.Where(s => s.Type == "VRCPhysBone").Select(s => s.Owner), nodes);
            node.AddSnapshot(script);
        }
        if (keys.Count != 0 || controller.Local != 0)
            root.AddSnapshot(new ObjectSnapshot("AvatarPlayback", "PlayableLayers",
                [Ref("controller", "RuntimeAnimatorController", Asset(controller, "AnimatorController"))]));
        return omitted;
    }

    static ObjectSnapshot AnimatorSettings(V fields)
    {
        F Option(string name, bool fallback = false) => Flag(name, Bool(fields, name, fallback));
        return new ObjectSnapshot("Animator.settings", "Animator", [
            Option("m_Enabled", true), Number("m_CullingMode", Int(fields, "m_CullingMode")),
            Number("m_UpdateMode", Int(fields, "m_UpdateMode")), Option("m_ApplyRootMotion"),
            Option("m_LinearVelocityBlending"), Option("m_StabilizeFeet"), Option("m_AnimatePhysics"),
            Option("m_HasTransformHierarchy", true), Option("m_AllowConstantClipSamplingOptimization", true),
            Option("m_KeepAnimatorStateOnDisable", Bool(fields, "m_KeepAnimatorControllerStateOnDisable")),
            Option("m_WriteDefaultValuesOnDisable")]);
    }

    // NetworkIDAssignment assigns one ID per PhysBone owner, including
    // inactive objects and disabled components. Colliders do not need IDs.
    static ObjectSnapshot NetworkIds(ObjectSnapshot descriptor, IEnumerable<SceneNode> owners,
        IReadOnlyDictionary<string, SceneNode> nodes)
    {
        string PathOf(SceneNode node)
        {
            var parts = new Stack<string>();
            while (node.ParentId != null)
            {
                parts.Push(node.Name);
                node = nodes[node.ParentId];
            }
            return string.Join("/", parts);
        }
        var pairs = descriptor.Fields.SingleOrDefault(f => f.Name == "networkIDs")?.Children.ToList() ?? [];
        var used = new HashSet<int>();
        var assigned = new HashSet<string>();
        foreach (var pair in pairs)
        {
            if (!used.Add(checked((int)pair["ID"].GetValue<long>())) || !assigned.Add(pair["gameObject"].GetValue<string>()))
                throw new InvalidDataException("Duplicate avatar network ID or owner.");
        }
        int next = 10;
        foreach (var owner in OrderNetworkOwners(owners.Distinct(), PathOf))
        {
            if (!assigned.Add(owner.Id)) continue;
            while (used.Contains(next)) next++;
            pairs.Add(Row("NetworkIDPair", Ref("gameObject", "$GameObject", owner.Id), Number("ID", next++),
                Items("SerializedTypeNames", "string", [])));
        }
        if (pairs.Count == 0) return descriptor;
        var ids = F.Group("networkIDs", "NetworkIDPair", pairs, "NetworkIDPair");
        return new(descriptor.Key, descriptor.TypeName, descriptor.Fields.Where(f => f.Name != "networkIDs").Append(ids),
            descriptor.TypeNamespace, descriptor.AssemblyName, descriptor.MonoScriptAssemblyName);
    }

    internal Func<string, V, bool>? MissingScriptAsset { get; init; }

    string Link(string type, V ptr) => Link(type, ptr, "");

    string Link(string type, V ptr, string owner)
    {
        var id = Pointer(ptr, owner);
        if (id.Guid.Length == 0 && local.TryGetValue(id.Local, out var obj) && type == $"PPtr<${obj.Type}>")
            return obj.Key;
        if (owner.Length != 0 && id.Local != 0)
        {
            if (id.Guid == owner && Field(ptr, "guid") == null && type == "PPtr<$Texture2D>" &&
                documents.TryGetValue(owner, out var assets))
            {
                if (assets.TryGetValue(id.Local, out var image) && image.Type == "Texture2D")
                    return texture(V.Reference(id.Local, owner, 2));
                if (!assets.ContainsKey(id.Local) && MissingScriptAsset?.Invoke(type, ptr) == true) return "";
            }
            if (!files.ContainsKey(id.Guid) && type is "PPtr<$VRCExpressionsMenu>" or "PPtr<$VRCExpressionParameters>" &&
                MissingScriptAsset?.Invoke(type, ptr) == true) return "";
        }
        return type switch
        {
            "PPtr<$RuntimeAnimatorController>" => Asset(id, "AnimatorController"),
            "PPtr<$AvatarMask>" => Asset(id, "AvatarMask"),
            "PPtr<$VRCExpressionParameters>" => Asset(id, "VRCExpressionParameters"),
            "PPtr<$VRCExpressionsMenu>" => Asset(id, "VRCExpressionsMenu"),
            "PPtr<$Texture2D>" => texture(ptr),
            _ => throw new InvalidDataException($"Unresolved {type} in avatar script.")
        };
    }

    Entry Read(Id id, string? expected = null, Yaml.Wire.YamlFile? input = null)
    {
        if (id.Local == 0 || string.IsNullOrEmpty(id.Guid))
            throw new InvalidDataException("Missing animation object reference.");
        if (!documents.TryGetValue(id.Guid, out var entries))
        {
            string path = resolve(id.Guid);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".anim" or ".controller" or ".asset" or ".mask"))
                throw new NotSupportedException($"Unsupported animation dependency ({extension}).");
            input ??= ReadDocuments(id, path);
            entries = new();
            foreach (var document in input.Documents)
            {
                var (name, value) = V.FromDocument(document).Entries.Single();
                long fileId = document.HasFileId ? document.FileId : throw new InvalidDataException("Animation object without file ID.");
                entries.Add(fileId, new(new(id.Guid, fileId), name.Scalar, value));
            }
            // Clip documents can have very large editor-only curves. Keep only
            // the projected snapshot after resolving the first reference.
            if (extension != ".anim") documents.Add(id.Guid, entries);
        }
        if (!entries.TryGetValue(id.Local, out var entry) || (expected != null && entry.Type != expected))
            throw new InvalidDataException($"Missing or incompatible {expected ?? "animation object"}.");
        return entry;
    }

    string Asset(Id id, string type, Entry? entry = null)
    {
        if (id.Local == 0) return "";
        if (keys.TryGetValue(id, out var known))
            return known.Type == type ? known.Key : throw new InvalidDataException("Mismatched playback asset type.");
        if (++depth > 128) throw new InvalidDataException("Playback dependency graph too deep.");
        string prefix = type switch
        {
            "AnimatorController" => "AvatarController", "AnimationClip" => "AvatarClip",
            "AvatarMask" => "AvatarMask", "StateMachineBehaviour" => "AvatarBehaviour",
            "VRCExpressionParameters" or "VRCExpressionsMenu" => "AvatarExpressions",
            _ => throw new NotSupportedException("Unsupported playback asset.")
        };
        entry ??= Read(id);
        string key = $"{prefix}.{keys.Count}";
        keys.Add(id, (key, type)); // Submenus may point back to their parents.
        ObjectSnapshot data;
        if (entry.Type == "MonoBehaviour")
        {
            string? script = Script(Field(entry.Fields, "m_Script"));
            if (script == null || (type == "StateMachineBehaviour" ?
                script is "VRCExpressionsMenu" or "VRCExpressionParameters" or "VRCAvatarDescriptor"
                    or "VRCPhysBone" or "VRCPhysBoneCollider" or "VRCStation" : type != script))
            {
                var source = Pointer(Field(entry.Fields, "m_Script"));
                throw new NotSupportedException($"Unsupported script for {type} (object {id.Local}, {ScriptIssue(source)}, fileID {source.Local}).");
            }
            data = AvatarScriptBuilder.Build(key, script, entry.Fields, (target, ptr) => Link(target, ptr, id.Guid));
        }
        else if (entry.Type != type)
            throw new InvalidDataException($"Incompatible playback asset for {type}.");
        else data = type switch
        {
            "AnimatorController" => Controller(entry, key),
            "AnimationClip" => Clip(entry, key),
            "AvatarMask" => Mask(entry.Fields, key),
            _ => throw new InvalidDataException("Expected a scriptable asset.")
        };
        root.AddSnapshot(data);
        if (type == "AnimationClip") SaveClip(entry, data);
        --depth;
        return key;
    }

    static ObjectSnapshot Mask(V v, string key)
    {
        byte[] body = Convert.FromHexString(v["m_Mask"].Scalar);
        if (body.Length != 13 * 4) throw new InvalidDataException("Expected 13 AvatarMask body parts.");
        return new ObjectSnapshot(key, "AvatarMask", [
            Text("name", Str(v, "m_Name")), Items("body", "bool", Enumerable.Range(0, 13)
                .Select(i => Flag("data", BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(i * 4)) != 0))),
            Items("transforms", "TransformMask", List(v, "m_Elements").Select(t =>
                Row("TransformMask", Text("path", Str(t, "m_Path")), Flag("active", Num(t, "m_Weight") > 0))))]);
    }
}
