// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HashLib4CSharp.Base;
using HashLib4CSharp.Interfaces;

namespace Unilacrum.AssetBundle
{
    // Non-scene, non-variant Win64 bundles built with Unity 6000.0.67f1.
    // These are local serialization IDs, independent of the upload destination.
    internal static class AvatarPathIds
    {
        internal static long Calculate(string guid, int fileType, long local)
        {
            if (guid.Length != 32 || guid.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new InvalidDataException("Expected a lowercase asset GUID.");
            var input = new byte[44];
            Encoding.ASCII.GetBytes(guid, 0, 32, input, 0);
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(32), fileType);
            BinaryPrimitives.WriteInt64LittleEndian(input.AsSpan(36), local);
            return BinaryPrimitives.ReadInt64LittleEndian(HashFactory.Crypto.CreateMD4().ComputeBytes(input).GetBytes());
        }

        internal static Dictionary<string, long> Confirmed(ObjectSnapshot packing)
        {
            var packed = new HashSet<long>(packing["packed"].Children.Select(row => row.GetValue<long>()));
            var ids = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var row in packing["objects"].Children)
            {
                long id = Calculate(row["guid"].GetValue<string>(), checked((int)row["fileType"].GetValue<long>()),
                    row["local"].GetValue<long>());
                if (id != 0 && id != 1 && packed.Contains(id) && !ids.TryAdd(row["key"].GetValue<string>(), id))
                    throw new InvalidDataException("Repeated avatar build input key.");
            }
            return ids;
        }

        internal static IReadOnlyDictionary<long, long> Map(ObjectSnapshot packing, PrefabPlan plan,
            SceneNode[] nodes, string root, AvatarProfile.Script[] scripts, long animator, long rig,
            IReadOnlyDictionary<string, long> shaders)
        {
            var ids = Confirmed(packing);
            var paths = new Dictionary<long, long>();
            void Bind(string key, long path)
            {
                if (path > 1 && ids.TryGetValue(key, out long id) && !paths.TryAdd(path, id))
                    throw new InvalidDataException("Ambiguous avatar build input.");
            }
            foreach (var node in nodes)
            {
                var obj = plan.Nodes[node.Id];
                Bind(node.Id + ".GameObject", obj.GameObject);
                Bind(node.Id + ".Transform", obj.Transform);
                Bind(node.Id + ".MeshFilter", obj.MeshFilter);
                Bind(node.Id + ".MeshRenderer", obj.MeshRenderer);
                Bind(node.Id + ".SkinnedMeshRenderer", obj.SkinnedMeshRenderer);
            }
            Bind(root + ".Animator", animator);
            Bind(root + ".AvatarDescriptor", plan.NextPath + scripts.Length);
            Bind(root + ".PipelineManager", plan.NextPath + scripts.Length + 1);
            Bind("Animator.avatar", rig);
            for (int i = 0; i < scripts.Length; i++)
            {
                var s = scripts[i];
                Bind($"MonoScript/{s.Assembly}/{s.Namespace}/{s.Name}", plan.NextPath + i);
            }
            foreach (var c in plan.Components.All) Bind(c.Snapshot.Key, c.Path);
            foreach (var pair in plan.Components.Anchors)
            {
                Bind(pair.Key + ".GameObject", pair.Value.GameObject);
                Bind(pair.Key + ".Transform", pair.Value.Transform);
            }
            foreach (var asset in plan.Playback.All) Bind(asset.Data.Key, asset.Path);
            foreach (var pair in plan.Materials) Bind("AvatarMaterial." + pair.Key, pair.Value);
            foreach (var pair in plan.Textures) Bind("AvatarTexture." + pair.Key, pair.Value);
            foreach (var pair in plan.RenderTargets) Bind(pair.Key, pair.Value.Path);
            foreach (var pair in plan.Audio) Bind(pair.Key, pair.Value.Path);
            foreach (var pair in shaders) Bind(pair.Key, pair.Value);
            foreach (var pair in plan.Meshes) Bind("AvatarMesh." + pair.Key, pair.Value);
            // A single imported mesh can produce several distinct skinned records.
            // Only reuse its ID when the mapping is one-to-one.
            foreach (var group in nodes.Where(n => n.Deformation != null).GroupBy(n => n.MeshId))
            {
                if (plan.Meshes.ContainsKey(group.Key) || group.Count() != 1) continue;
                var reference = plan.Nodes[group.Single().Id].MeshReference;
                if (reference.File == 0) Bind("AvatarMesh." + group.Key, reference.Path);
            }
            return paths;
        }
    }
}
