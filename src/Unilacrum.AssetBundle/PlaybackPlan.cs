// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    internal sealed class PlaybackPlan
    {
        internal sealed class Asset
        {
            internal readonly ObjectSnapshot Data;
            internal readonly int ClassId;
            internal readonly long Path;
            internal readonly ComponentLayout? Script;
            internal readonly string? ScriptName;

            internal Asset(ObjectSnapshot data, int classId, long path)
            {
                Data = data;
                ClassId = classId;
                Path = path;
                if (classId != 114) return;
                Script = ComponentLayout.PlaybackScript(data);
                // Older captures omitted the asset name. An explicit empty name
                // is a valid value and must stay empty.
                if (data.Fields.FirstOrDefault(f => f.Name == "m_Name") is { } name)
                {
                    if (name.TypeName != "string" || name.IsReference)
                        throw new InvalidDataException($"Invalid scriptable asset name on {data.Key}.");
                    ScriptName = name.GetValue<string>();
                }
            }
        }

        readonly Dictionary<string, Asset> assets = new();
        internal IEnumerable<Asset> All => assets.Values.Where(asset => asset.Path != 0);
        internal readonly ObjectSnapshot? Settings;
        internal IEnumerable<ComponentLayout> Scripts => All.Where(a => a.Script != null).Select(a => a.Script!);

        internal PlaybackPlan(SceneNode? root, ref long next)
        {
            if (root == null) return;
            root.Snapshots.TryGetValue("AvatarPlayback", out Settings);
            // Controller layers compile the mask into their own data. Only
            // a descriptor layer holds a pointer to a standalone AvatarMask.
            // Older captures keep the descriptor layers in AvatarPlayback.
            var masks = new HashSet<string>(root.Snapshots.Values
                .Where(s => s.Key is "AvatarDescriptor" or "AvatarPlayback")
                .SelectMany(s => s.Fields)
                .Where(f => f.Name is "baseAnimationLayers" or "specialAnimationLayers")
                .SelectMany(f => f.Children).SelectMany(layer => layer.Children)
                .Where(field => field.Name == "mask" && field.IsReference)
                .Select(field => field.GetValue<string>()), StringComparer.Ordinal);
            foreach (var s in root.Snapshots.Values)
            {
                int id = s.Key.Split('.')[0] switch
                {
                    "AvatarClip" => s.TypeName == "AnimationClip" ? 74 : -1,
                    "AvatarController" => s.TypeName == "AnimatorController" ? 91 : -1,
                    "AvatarMask" => s.TypeName == "AvatarMask" ? 319 : -1,
                    "AvatarBehaviour" or "AvatarExpressions" => 114,
                    _ => 0
                };
                if (id == 0) continue;
                if (Settings == null || id < 0) throw new InvalidDataException($"Invalid playback asset {s.Key}.");
                long path = id == 319 && !masks.Contains(s.Key) ? 0 : next++;
                assets.Add(s.Key, new Asset(s, id, path));
            }
        }

        internal Asset? Find(SnapshotField field, string type)
        {
            if (!field.IsReference || field.TypeName != $"PPtr<{type}>")
                throw new InvalidDataException($"Expected {type} reference at {field.Name}.");
            string key = field.GetValue<string>();
            if (key.Length == 0) return null;
            if (!assets.TryGetValue(key, out var asset) || !(type.TrimStart('$') switch
                {
                    "RuntimeAnimatorController" => asset.ClassId == 91,
                    "StateMachineBehaviour" => key.StartsWith("AvatarBehaviour.", StringComparison.Ordinal),
                    var name => name == asset.Data.TypeName
                }))
                throw new InvalidDataException($"Unresolved {type} at {field.Name} ({key}).");
            return asset;
        }

        internal long Link(SnapshotField field, string type)
        {
            var asset = Find(field, type);
            if (asset?.Path == 0) throw new InvalidDataException($"No standalone record for {asset.Data.Key}.");
            return asset?.Path ?? 0;
        }

        // Older snapshots only contain numeric tracks.
        internal static IReadOnlyList<SnapshotField> MaterialCurves(ObjectSnapshot clip)
        {
            var field = clip.Fields.SingleOrDefault(f => f.Name == "materialCurves");
            if (field == null) return Array.Empty<SnapshotField>();
            if (field.ElementType != "MaterialCurve")
                throw new InvalidDataException("Expected a material curve array.");
            return field.Children;
        }

        internal IEnumerable<SnapshotField> AnimatedMaterialCurves() =>
            All.Where(item => item.ClassId == 74).SelectMany(item => MaterialCurves(item.Data));

        internal IEnumerable<SnapshotField> AnimatedMaterials() =>
            AnimatedMaterialCurves().SelectMany(curve => curve["frames"].Children).Select(frame => frame["material"]);
    }
}
