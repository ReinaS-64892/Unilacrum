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

    // Standard, unambiguous T-pose names only. Do not guess arbitrary aliases or
    // bind a limb to another skeleton in a file containing multiple characters.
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
        var nodes = new Dictionary<string, SceneNode>(StringComparer.Ordinal);
        foreach (var n in scene.Nodes)
            if (!nodes.TryAdd(n.Name, n)) return false;
        if (!RequiredBones.All(nodes.ContainsKey)) return false;
        var root = scene.Nodes.Single(n => n.ParentId == null);
        var hips = nodes["Hips"];
        if (hips.ParentId != root.Id) return false;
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
            .Select(n => new SceneHumanBone(n, n)).ToArray();
        // Undo the FBX root axis compensation at the pelvis in the avatar pose
        // only. The imported Transform hierarchy keeps its original orientation.
        var inverse = Quaternion.Inverse(root.LocalRotation);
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
        skeleton = scene.Nodes.Select(n => new SceneSkeletonBone(n.Name,
            n == hips ? Vector3.Transform(pelvis, inverse) : n.LocalPosition,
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
