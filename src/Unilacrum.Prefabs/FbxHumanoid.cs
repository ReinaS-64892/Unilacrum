// SPDX-License-Identifier: AGPL-3.0-or-later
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
        "Head", "LeftUpperArm", "RightUpperArm", "LeftLowerArm", "RightLowerArm", "LeftHand", "RightHand"
    };
    static readonly string[] OptionalBones = {
        "Neck", "LeftShoulder", "RightShoulder", "LeftToes", "RightToes"
    };

    // The Editor leaves a small residual angle in its inferred arm pose.
    // Synthetic angle sweeps show a 5 degree band and normalized linear
    // interpolation for small corrections, spherical interpolation above it.
    static Quaternion PoseCorrection(Vector3 direction, Vector3 target, float limit)
    {
        if (direction.LengthSquared() < 1e-12f) return Quaternion.Identity;
        var from = Vector3.Normalize(direction);
        float dot = Math.Clamp(Vector3.Dot(from, target), -1, 1);
        float angle = MathF.Acos(dot) * (180 / MathF.PI);
        if (angle <= limit * .99f || dot <= -.999999f) return Quaternion.Identity;
        var turn = Quaternion.Normalize(new Quaternion(Vector3.Cross(from, target), 1 + dot));
        float amount = Math.Min(1, 1.05f - limit / angle);
        return turn.W > .95f ? Quaternion.Lerp(Quaternion.Identity, turn, amount)
            : Quaternion.Slerp(Quaternion.Identity, turn, amount);
    }

    static readonly string[] Fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
    static readonly string[] Phalanges = { "Proximal", "Intermediate", "Distal" };

    static IEnumerable<(string Finger, SceneNode Bone)> MapFingers(SceneNode hand,
        ILookup<string?, SceneNode> children, Quaternion handRotation)
    {
        static string? Label(string name) =>
            Fingers.FirstOrDefault(f => name.Contains(f, StringComparison.OrdinalIgnoreCase)) ??
            (name.Contains("Pinky", StringComparison.OrdinalIgnoreCase) ? "Little" : null);

        // Skip isolated attachments and order the bases by their position in the
        // corrected pose. The original sibling order is not anatomical.
        var bases = children[hand.Id].Select(n => (Bone: n, Finger: Label(n.Name)))
            .Where(b => b.Finger != null || children.Contains(b.Bone.Id))
            .OrderByDescending(b => Vector3.Transform(b.Bone.LocalPosition * hand.LocalScale, handRotation).Z)
            .ToArray();
        if (bases.Length == 0 || bases.Length > Fingers.Length) yield break;
        var used = new HashSet<string>();
        foreach (var b in bases)
            if (b.Finger != null && !used.Add(b.Finger)) yield break;
        // Without a named thumb the Editor starts partial hands at the index finger.
        var available = Fingers.Skip(bases.Length == Fingers.Length ? 0 : 1).Where(f => !used.Contains(f)).ToArray();
        int next = 0;
        foreach (var b in bases)
            yield return (b.Finger ?? available[next++], b.Bone);
    }

    // Use the common path to the head and both arms, excluding the pelvis.
    // Branches above a shoulder attachment cannot drive the whole chest.
    static bool MapTorso(Dictionary<string, SceneNode> nodes, Dictionary<string, SceneNode> byId,
        List<SceneHumanBone> mapping)
    {
        var hips = nodes["Hips"];
        List<SceneNode> PathTo(string key)
        {
            var path = new List<SceneNode>();
            var node = nodes[key];
            while (node != hips)
            {
                if (node.ParentId == null) return [];
                path.Add(node);
                node = byId[node.ParentId];
            }
            path.Reverse();
            return path;
        }
        var head = PathTo("Head");
        var left = PathTo("LeftUpperArm");
        var right = PathTo("RightUpperArm");
        int shared = 0;
        while (shared < head.Count - 1 && shared < left.Count - 1 && shared < right.Count - 1 &&
            head[shared] == left[shared] && head[shared] == right[shared]) shared++;
        if (shared == 0 || head.Take(shared).Any(n => mapping.Any(b => b.BoneName == n.Name)))
            return false;

        // Two segments can yield either one or two mapped bones. Approximate
        // the observed boundary using the lengths above and below the chest.
        if (shared < 3)
        {
            mapping.Add(new SceneHumanBone(head[0].Name, "Spine"));
            if (shared == 2)
            {
                float low = head[0].LocalPosition.Length();
                float mid = head[1].LocalPosition.Length();
                int neck = nodes.TryGetValue("Neck", out var neckNode) ? head.IndexOf(neckNode) : -1;
                float high = 0;
                for (int i = 2; i <= Math.Max(2, neck); i++)
                    high += head[i].LocalPosition.Length();
                // On long neck paths the observed choice reverses except for
                // very short middle segments. These cutoffs are empirical.
                bool shortMiddle = mid < .875f * MathF.Sqrt(low * high);
                bool longNeck = low < .4f * high;
                if (mid > 0 && (mid < .4f * low || shortMiddle != longNeck))
                    mapping.Add(new SceneHumanBone(head[1].Name, "Chest"));
            }
            return true;
        }

        // Zero-based attachment points observed in uniform chains in Unity
        // 6000.0. The choices are discrete, not evenly spaced. In longer
        // chains the Editor could no longer find the head in the test rigs.
        if (shared > 11) return false;
        var (spine, chest, upper) = shared switch
        {
            3 or 4 => (0, 1, 2),
            5 or 6 => (0, 1, 3),
            7 or 8 => (0, 2, 5),
            9 => (1, 3, 6),
            10 => (1, 4, 7),
            11 => (2, 5, 8),
            _ => throw new InvalidOperationException()
        };
        mapping.Add(new SceneHumanBone(head[spine].Name, "Spine"));
        mapping.Add(new SceneHumanBone(head[chest].Name, "Chest"));
        mapping.Add(new SceneHumanBone(head[upper].Name, "UpperChest"));
        return true;
    }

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
        foreach (var side in new[] { "Left", "Right" })
            if (!Below(side+"LowerArm", side+"UpperArm") ||
                !Below(side+"Hand", side+"LowerArm") || !Below(side+"UpperLeg", "Hips") ||
                !Below(side+"LowerLeg", side+"UpperLeg") || !Below(side+"Foot", side+"LowerLeg")) return false;
        var mapping = RequiredBones.Concat(OptionalBones.Where(n => nodes.ContainsKey(n) && Below(n, "Hips")))
            .Select(n => new SceneHumanBone(nodes[n].Name, n)).ToList();
        if (!MapTorso(nodes, byId, mapping)) return false;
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
        Vector3 Relative(SceneNode n)
        {
            var p = n.LocalPosition;
            for (var parent = byId[n.ParentId!]; parent != hips; parent = byId[parent.ParentId!])
                p = parent.LocalPosition + Vector3.Transform(p * parent.LocalScale, parent.LocalRotation);
            return p;
        }
        // Some exporters already counter-rotate the pelvis. Compare the actual
        // torso direction with and without the parent rotation. Keep the existing
        // axis correction on ties (including pure yaw) and degenerate offsets.
        var torso = Vector3.Transform(Relative(nodes["Head"]) * hips.LocalScale, hips.LocalRotation);
        bool upright = Vector3.Transform(torso, parentRotation).Y > torso.Y + 1e-5f * torso.Length();
        var pelvis = Vector3.Transform(hips.LocalPosition, parentWorld);
        float scale = Vector3.TransformNormal(Vector3.UnitY, parentWorld).Length();
        float height = upright ? pelvis.Y : hips.LocalPosition.Y * scale;
        // On upright T-poses the Editor places the toes 3% of the vertical
        // upper-leg-to-toe span above the ground, excluding the pelvis offset.
        if (nodes.ContainsKey("LeftToes") && nodes.ContainsKey("RightToes") &&
            Below("LeftToes", "LeftFoot") && Below("RightToes", "RightFoot"))
        {
            float Vertical(string name)
            {
                var offset = Relative(nodes[name]);
                if (!upright) return offset.Y * scale;
                var local = Vector3.Transform(offset * hips.LocalScale, hips.LocalRotation);
                return Vector3.TransformNormal(local, parentWorld).Y;
            }
            float Height(string side)
            {
                float toe = Vertical(side+"Toes");
                return -toe + .03f * (Vertical(side+"UpperLeg") - toe);
            }
            height = (Height("Left") + Height("Right")) * .5f;
        }
        // Centre the pose laterally and ground it vertically, preserving depth.
        var target = new Vector3(0, height, pelvis.Z);
        var rotations = new Dictionary<SceneNode, Quaternion>();
        if (!upright) rotations[hips] = Quaternion.Inverse(parentRotation) * hips.LocalRotation;
        Quaternion Local(SceneNode n) => rotations.GetValueOrDefault(n, n.LocalRotation);

        // Correct the upper arm first so the elbow sees its updated parent pose.
        // Measure joint-to-joint directions even when twist nodes intervene.
        Quaternion ParentRotation(SceneNode bone)
        {
            var rotation = Quaternion.Identity;
            for (var id = bone.ParentId; id != null; id = byId[id].ParentId)
                rotation = Local(byId[id]) * rotation;
            return rotation;
        }
        Vector3 Align(SceneNode bone, SceneNode end, Vector3 axis, float limit = 5)
        {
            var direction = end.LocalPosition;
            for (var n = byId[end.ParentId!]; n != bone; n = byId[n.ParentId!])
                direction = n.LocalPosition + Vector3.Transform(direction * n.LocalScale, Local(n));
            var parent = ParentRotation(bone);
            var world = parent * Local(bone);
            var vector = Vector3.Transform(direction * bone.LocalScale, world);
            var correction = PoseCorrection(vector, axis, limit);
            if (correction != Quaternion.Identity)
                rotations[bone] = Quaternion.Normalize(Quaternion.Inverse(parent) * correction * world);
            return vector.LengthSquared() < 1e-12f ? axis : Vector3.Normalize(Vector3.Transform(vector, correction));
        }
        var children = scene.Nodes.ToLookup(n => n.ParentId);
        foreach (var side in new[] { "Left", "Right" })
        {
            var axis = side == "Left" ? -Vector3.UnitX : Vector3.UnitX;
            Align(nodes[side+"UpperArm"], nodes[side+"LowerArm"], axis);
            Align(nodes[side+"LowerArm"], nodes[side+"Hand"], axis);
            var hand = nodes[side+"Hand"];
            var handRotation = ParentRotation(hand) * Local(hand);
            var fingers = MapFingers(hand, children, handRotation).ToArray();
            var middle = fingers.FirstOrDefault(f => f.Finger == "Middle").Bone;
            var forward = middle == null ? axis : Vector3.Transform(middle.LocalPosition * hand.LocalScale, handRotation);
            forward = forward.LengthSquared() < 1e-12f ? axis : Vector3.Normalize(forward);
            // Thumb points diagonally across the palm. Subsequent joints follow
            // the preceding segment, including its residual bend.
            foreach (var (finger, first) in fingers)
            {
                var targetAxis = finger == "Thumb" ? Vector3.Transform(forward,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, side == "Left" ? MathF.PI / 4 : -MathF.PI / 4)) : forward;
                var bone = first;
                for (int segment = 0; segment < Phalanges.Length; segment++)
                {
                    mapping.Add(new SceneHumanBone(bone.Name, $"{side} {finger} {Phalanges[segment]}"));
                    var ends = children[bone.Id].Take(2).ToArray();
                    if (ends.Length != 1) break;
                    targetAxis = Align(bone, ends[0], targetAxis, segment == 0 ? 10 : 5);
                    bone = ends[0];
                }
            }
        }
        human = mapping.ToArray();
        // A HumanDescription stores each subtree contiguously. The FBX node
        // table may instead list all siblings before their children.
        IEnumerable<SceneNode> DepthFirst()
        {
            var stack = new Stack<SceneNode>();
            stack.Push(scene.Roots.Single());
            while (stack.TryPop(out var node))
            {
                yield return node;
                foreach (var child in children[node.Id].Reverse()) stack.Push(child);
            }
        }
        skeleton = DepthFirst().Select(n => new SceneSkeletonBone(n.Name,
            n == hips ? Vector3.Transform(target, worldToParent) : n.LocalPosition,
            Local(n), n.LocalScale,
            n.ParentId == null ? "" : byId[n.ParentId].Name)).ToArray();
        return true;
    }

    internal static SceneHumanDescription? ReadDescription(YamlMapping importer, SceneDocument? scene = null)
    {
        var d = Map(importer, "humanDescription");
        var human = Entries(d, "human").Select(Human).ToArray();
        var skeleton = Entries(d, "skeleton").Select(Skeleton).ToArray();
        bool infer = human.Length == 0 || skeleton.Length == 0;
        if (infer && (scene == null || GetSetting(importer, "autoGenerateAvatarMappingIfUnspecified") == "0" ||
            !Infer(scene, out human, out skeleton))) return null;
        return new SceneHumanDescription(human, skeleton,
            Number(d, "armTwist", .5f), Number(d, "foreArmTwist", .5f), Number(d, "upperLegTwist", .5f),
            Number(d, "legTwist", .5f), Number(d, "armStretch", .05f), Number(d, "legStretch", .05f),
            Number(d, "feetSpacing"), !infer && GetSetting(d, "hasTranslationDoF") == "1");
    }

    internal static SceneHumanoidAvatar? ReadAvatar(YamlMapping importer, SceneDocument scene, string name, bool cull)
    {
        var d = Map(importer, "humanDescription");
        return ReadDescription(importer, scene)?.CreateAvatar(name, cull,
            GetSetting(d, "hasExtraRoot") == "1", Number(d, "globalScale", 1),
            GetSetting(d, "skeletonHasParents") switch { "1" => true, "0" => false, _ => null });
    }
}
