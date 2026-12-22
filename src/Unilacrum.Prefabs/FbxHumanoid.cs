using System.Globalization;
using System.Numerics;
using Unilacrum.Yaml;
using static Unilacrum.Prefabs.FbxModel;

namespace Unilacrum.Prefabs;

internal static class FbxHumanoid
{
    static string Required(YamlMapping map, string key) =>
        GetSetting(map, key) ?? throw new InvalidDataException($"Missing humanoid {key}.");

    static float Number(YamlMapping? map, string key, float fallback = 0) =>
        GetSetting(map, key) is not string text ? fallback :
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? value : throw new InvalidDataException($"Invalid humanoid {key}.");

    static YamlMapping? Map(YamlMapping? map, string key) =>
        map?.Values(key).SingleOrDefault() as YamlMapping;

    static Vector3 Vector(YamlMapping? map, string key, float fallback = 0)
    {
        var v = Map(map, key);
        return new Vector3(Number(v, "x", fallback), Number(v, "y", fallback), Number(v, "z", fallback));
    }

    static SceneHumanBone Human(YamlMapping bone)
    {
        var limit = Map(bone, "limit");
        return new SceneHumanBone(Required(bone, "boneName"), Required(bone, "humanName"),
            GetSetting(limit, "modified") != "1", Vector(limit, "min"), Vector(limit, "max"),
            Vector(limit, "value"), Number(limit, "length"));
    }

    static SceneSkeletonBone Skeleton(YamlMapping bone) =>
        new(Required(bone, "name"), Vector(bone, "position"),
            new Quaternion(Vector(bone, "rotation"), Number(Map(bone, "rotation"), "w", 1)),
            Vector(bone, "scale", 1), GetSetting(bone, "parentName") ?? "");

    static IEnumerable<YamlMapping> Entries(YamlMapping? map, string key)
    {
        if (map?.Values(key).SingleOrDefault() is not { } value) yield break;
        if (value is not YamlSequence list) throw new InvalidDataException($"Expected humanoid {key} list.");
        foreach (var item in list.Items)
            yield return item as YamlMapping ?? throw new InvalidDataException($"Invalid humanoid {key} entry.");
    }

    // Resolve one complete T-pose hierarchy. Never mix prefixes across characters.
    static readonly string[] RequiredBones = {
        "Hips", "LeftUpperLeg", "RightUpperLeg", "LeftLowerLeg", "RightLowerLeg", "LeftFoot", "RightFoot",
        "Spine", "Head", "LeftUpperArm", "RightUpperArm", "LeftLowerArm", "RightLowerArm", "LeftHand", "RightHand"
    };
    static readonly string[] OptionalBones = {
        "Neck", "LeftShoulder", "RightShoulder", "LeftToes", "RightToes"
    };

    static bool Infer(SceneDocument scene, out SceneHumanBone[] human, out SceneSkeletonBone[] skeleton)
    {
        human = [];
        skeleton = [];
        var candidates = scene.Nodes.Where(n => n.Name.EndsWith("Hips", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length != 1) return false;
        var hips = candidates[0];
        if (hips.ParentId == null) return false;
        var prefix = hips.Name[..^4];
        var nodes = new Dictionary<string, SceneNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in scene.Nodes)
        {
            if (!n.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var key = n.Name[prefix.Length..];
            if (key.Length > 2 && key[^2] is '.' or '_' or '-')
                key = char.ToUpperInvariant(key[^1]) switch
                {
                    'L' => "Left" + key[..^2],
                    'R' => "Right" + key[..^2],
                    _ => key
                };
            if (!nodes.TryAdd(key, n)) return false;
        }
        if (!RequiredBones.All(nodes.ContainsKey)) return false;
        var byId = scene.Nodes.ToDictionary(n => n.Id);
        bool Below(string bone, string ancestor)
        {
            for (var n = nodes[bone]; n.ParentId != null; n = byId[n.ParentId])
                if (n.ParentId == nodes[ancestor].Id) return true;
            return false;
        }
        if (!Below("Spine", "Hips") || !Below("Head", "Spine")) return false;
        foreach (var side in new[] { "Left", "Right" })
            if (!Below(side+"UpperArm", "Spine") || !Below(side+"LowerArm", side+"UpperArm") ||
                !Below(side+"Hand", side+"LowerArm") || !Below(side+"UpperLeg", "Hips") ||
                !Below(side+"LowerLeg", side+"UpperLeg") || !Below(side+"Foot", side+"LowerLeg")) return false;
        human = RequiredBones.Concat(OptionalBones.Where(n => nodes.ContainsKey(n) && Below(n, "Hips")))
            .Select(n => new SceneHumanBone(nodes[n].Name, n)).ToArray();
        // Undo the FBX root axis compensation at the pelvis in the avatar pose
        // only. The imported Transform hierarchy keeps its original orientation.
        var parentRotation = Quaternion.Identity;
        var parentWorld = Matrix4x4.Identity;
        for (var parent = byId[hips.ParentId]; ; parent = byId[parent.ParentId])
        {
            parentWorld *= Matrix4x4.CreateScale(parent.LocalScale) *
                Matrix4x4.CreateFromQuaternion(parent.LocalRotation) * Matrix4x4.CreateTranslation(parent.LocalPosition);
            parentRotation = parent.LocalRotation * parentRotation;
            if (parent.ParentId == null) break;
        }
        if (!Matrix4x4.Invert(parentWorld, out var worldToParent)) return false;
        var inverse = Quaternion.Inverse(parentRotation);
        var pelvis = hips.LocalPosition;
        // On upright T-poses the Editor places the toes 3% of the vertical
        // upper-leg-to-toe span above the ground, excluding the pelvis offset.
        if (nodes.ContainsKey("LeftToes") && nodes.ContainsKey("RightToes") &&
            Below("LeftToes", "LeftFoot") && Below("RightToes", "RightFoot"))
        {
            Vector3 Relative(SceneNode n)
            {
                var p = n.LocalPosition;
                for (var parent = byId[n.ParentId!]; parent != hips; parent = byId[parent.ParentId!])
                    p = parent.LocalPosition + Vector3.Transform(p * parent.LocalScale, parent.LocalRotation);
                return p;
            }
            float Height(string side)
            {
                float toe = Relative(nodes[side+"Toes"]).Y;
                return -toe + .03f * (Relative(nodes[side+"UpperLeg"]).Y - toe);
            }
            pelvis.Y = (Height("Left") + Height("Right")) * .5f;
        }
        // Centre the pose laterally and ground it vertically, preserving depth.
        float height = pelvis.Y * Vector3.TransformNormal(Vector3.UnitY, parentWorld).Length();
        float depth = Vector3.Transform(hips.LocalPosition, parentWorld).Z;
        var target = new Vector3(0, height, depth);
        skeleton = scene.Nodes.Select(n => new SceneSkeletonBone(n.Name,
            n == hips ? Vector3.Transform(target, worldToParent) : n.LocalPosition,
            n == hips ? inverse * n.LocalRotation : n.LocalRotation, n.LocalScale,
            n.ParentId == null ? "" : byId[n.ParentId].Name)).ToArray();
        return true;
    }

    internal static SceneHumanoidAvatar? Read(string name, YamlMapping importer, SceneDocument scene, bool cull)
    {
        var d = Map(importer, "humanDescription");
        var human = Entries(d, "human").Select(Human).ToArray();
        var skeleton = Entries(d, "skeleton").Select(Skeleton).ToArray();
        bool infer = human.Length == 0 || skeleton.Length == 0;
        if (infer && (GetSetting(importer, "autoGenerateAvatarMappingIfUnspecified") == "0" ||
            !Infer(scene, out human, out skeleton))) return null;
        return new SceneHumanoidAvatar(name, human, skeleton,
            Number(d, "armTwist", .5f), Number(d, "foreArmTwist", .5f), Number(d, "upperLegTwist", .5f),
            Number(d, "legTwist", .5f), Number(d, "armStretch", .05f), Number(d, "legStretch", .05f),
            Number(d, "feetSpacing"), !infer && GetSetting(d, "hasTranslationDoF") == "1", cull);
    }
}
