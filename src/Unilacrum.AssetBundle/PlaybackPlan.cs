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

            internal Asset(ObjectSnapshot data, int classId, long path)
            {
                Data = data;
                ClassId = classId;
                Path = path;
                if (classId == 114) Script = ComponentLayout.PlaybackScript(data);
            }
        }

        readonly Dictionary<string, Asset> assets = new();
        internal IEnumerable<Asset> All => assets.Values;
        internal readonly ObjectSnapshot? Settings;
        internal IEnumerable<ComponentLayout> Scripts => All.Where(a => a.Script != null).Select(a => a.Script!);

        internal PlaybackPlan(SceneNode? root, ref long next)
        {
            if (root == null) return;
            root.Snapshots.TryGetValue("AvatarPlayback", out Settings);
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
                assets.Add(s.Key, new Asset(s, id, next++));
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

        internal long Link(SnapshotField field, string type) => Find(field, type)?.Path ?? 0;

        // Older snapshots only contain numeric tracks.
        internal static IReadOnlyList<SnapshotField> MaterialCurves(ObjectSnapshot clip)
        {
            var field = clip.Fields.SingleOrDefault(f => f.Name == "materialCurves");
            if (field == null) return Array.Empty<SnapshotField>();
            if (field.ElementType != "MaterialCurve")
                throw new InvalidDataException("Expected a material curve array.");
            return field.Children;
        }

        internal IEnumerable<SnapshotField> AnimatedMaterials() =>
            All.Where(item => item.ClassId == 74).SelectMany(item => MaterialCurves(item.Data))
                .SelectMany(curve => curve["frames"].Children).Select(frame => frame["material"]);

        internal void WriteLayers(BinaryWriter writer, string name, params int[] expected)
        {
            var records = Settings![name];
            writer.Write(expected.Length);
            if (records.ElementType != "CustomAnimLayer" || records.Children.Count != expected.Length)
                throw new InvalidDataException($"Invalid playable layer count in {name}.");
            for (int i = 0; i < expected.Length; i++)
            {
                var layer = records.Children[i];
                if (layer["type"].GetValue<long>() != expected[i])
                    throw new InvalidDataException($"Incorrect playable layer order in {name}.");
                writer.Write(layer["isEnabled"].GetValue<bool>() ? 1 : 0);
                writer.Write(expected[i]);
                PrefabBundleWriter.Reference(writer, Link(layer["animatorController"], "$RuntimeAnimatorController"));
                PrefabBundleWriter.Reference(writer, Link(layer["mask"], "$AvatarMask"));
                writer.Write(layer["isDefault"].GetValue<bool>() ? 1 : 0);
            }
        }
    }
}
