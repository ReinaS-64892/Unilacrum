using System;
using System.IO;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        static void WriteDescriptor(BinaryWriter body, AvatarProfile profile, SceneNode root, PrefabPlan plan)
        {
            root.Snapshots.TryGetValue("AvatarDescriptor", out var snapshot);
            if (snapshot != null && (snapshot.TypeName != profile.Descriptor.Name ||
                (snapshot.TypeNamespace.Length != 0 && snapshot.TypeNamespace != profile.Descriptor.Namespace) ||
                (snapshot.AssemblyName.Length != 0 && snapshot.AssemblyName != profile.Descriptor.Assembly)))
                throw new InvalidDataException("AvatarDescriptor snapshot does not match the profile script.");
            var fields = snapshot?.Fields ?? Array.Empty<SnapshotField>();

            SnapshotField? Find(string name, string type)
            {
                SnapshotField? field = null;
                foreach (var candidate in fields)
                {
                    if (candidate.Name != name) continue;
                    if (field != null || candidate.TypeName != type)
                        throw new InvalidDataException($"Expected one {type} field named '{name}'.");
                    field = candidate;
                }
                return field;
            }

            T Scalar<T>(string name, string type, T fallback)
            {
                var field = Find(name, type);
                if (field == null) return fallback;
                if (field.IsReference)
                    throw new InvalidDataException($"Expected a scalar for '{name}'.");
                return field.GetValue<T>();
            }

            long Resolve(string name, string target, Func<NodeReferences, long> path)
            {
                var field = Find(name, $"PPtr<${target}>");
                if (field == null) return 0;
                if (!field.IsReference)
                    throw new InvalidDataException($"Expected a reference for '{name}'.");
                string key = field.GetValue<string>();
                if (key.Length == 0) return 0;
                if (!plan.Nodes.TryGetValue(key, out var node) || path(node) == 0)
                    throw new InvalidDataException($"'{name}' does not resolve to a {target} on node '{key}'.");
                return path(node);
            }

            void Rotation(string name)
            {
                var field = Find(name, "Quaternion");
                const string axes = "xyzw";
                if (field != null && (field.IsArray || field.Children.Count != axes.Length))
                    throw new InvalidDataException($"Expected four quaternion components for '{name}'.");
                for (int i = 0; i < axes.Length; i++)
                {
                    var part = field?.Children[i];
                    if (part != null && (part.Name != axes[i].ToString() || part.TypeName != "float"))
                        throw new InvalidDataException($"Unexpected quaternion component in '{name}'.");
                    float value = part?.GetValue<float>() ?? (axes[i] == 'w' ? 1f : 0f);
                    if (!float.IsFinite(value))
                        throw new InvalidDataException($"Non-finite quaternion component in '{name}'.");
                    body.Write(value);
                }
            }

            long lipSync = Scalar("lipSync", "Enum", 0L);
            if (lipSync is < int.MinValue or > int.MaxValue)
                throw new InvalidDataException("Expected a 32-bit value for 'lipSync'.");
            var visemes = Find("VisemeBlendShapes", "vector");
            if (visemes != null && visemes.ElementType != "string")
                throw new InvalidDataException("Expected a string array for 'VisemeBlendShapes'.");

            Text(body, ""); // Name
            Vector(body, profile.ViewPosition);
            body.Write((int)lipSync);
            Reference(body, Resolve("lipSyncJawBone", "Transform", node => node.Transform));
            Rotation("lipSyncJawClosed");
            Rotation("lipSyncJawOpen");
            Reference(body, Resolve("VisemeSkinnedMesh", "SkinnedMeshRenderer", node => node.SkinnedMeshRenderer));
            Text(body, Scalar("MouthOpenBlendShapeName", "string", ""));
            body.Write(visemes?.Children.Count ?? 0);
            if (visemes != null)
                foreach (var viseme in visemes.Children)
                {
                    if (viseme.TypeName != "string" || viseme.IsReference)
                        throw new InvalidDataException("Expected string entries in 'VisemeBlendShapes'.");
                    Text(body, viseme.GetValue<string>());
                }
            body.Write(Scalar("autoFootsteps", "bool", true));
            Align(body, 4);
            body.Write(Scalar("autoLocomotion", "bool", true));
            Align(body, 4);
            Text(body, ""); // unityVersion
            Text(body, ""); // sdkVersion
            long Link(SnapshotField field) => plan.Components.Resolve(plan, field);
            var network = Find("networkIDs", "NetworkIDPair");
            if (network == null) body.Write(0);
            else ComponentLayout.NetworkIds.Encode(body, network, Link);
            var playback = plan.Playback;
            bool custom = false;
            if (playback.Settings is { } settings)
            {
                bool expressions = settings["customExpressions"].GetValue<bool>();
                body.Write(expressions ? 1 : 0);
                Reference(body, expressions ? playback.Link(settings["expressionsMenu"], "$VRCExpressionsMenu") : 0);
                Reference(body, expressions ? playback.Link(settings["expressionParameters"], "$VRCExpressionParameters") : 0);
                custom = settings["customizeAnimationLayers"].GetValue<bool>();
                body.Write(custom ? 1 : 0);
            }
            void Defaults(params int[] types)
            {
                body.Write(types.Length);
                foreach (int type in types)
                {
                    body.Write(0); // isEnabled (unused for defaults), padded
                    body.Write(type);
                    Reference(body, 0); // animatorController
                    Reference(body, 0); // mask
                    body.Write(1); // isDefault, padded
                }
            }
            if (custom)
            {
                playback.WriteLayers(body, "baseAnimationLayers", root.HumanoidAvatar == null ?
                    new[] { 0, 4, 5 } : new[] { 0, 2, 3, 4, 5 });
                playback.WriteLayers(body, "specialAnimationLayers", 6, 7, 8);
            }
            else if (root.HumanoidAvatar != null)
            {
                Defaults(0, 2, 3, 4, 5); // Base, Additive, Gesture, Action, FX
                Defaults(6, 7, 8);       // Sitting, T-pose, IK pose
            }
            else
            {
                body.Write(0);
                body.Write(0);
            }
            if (Find("collider_head", "ColliderConfig") != null)
                foreach (var field in ComponentLayout.DescriptorColliders())
                    field.Encode(body, Find(field.Name, field.Type) ??
                        throw new InvalidDataException($"Missing {field.Name}."), Link);
        }
    }
}
