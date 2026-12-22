using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Unilacrum.AssetBundle
{
    /// <summary>Unity 6000.0.67f1 standalone, one transform-only prefab, embedded type trees.</summary>
    public static class PrefabBundleWriter
    {
        public static void Write(Stream output, SceneDocument scene, string bundleName,
            BundleTarget target, BundleCompression compression = BundleCompression.None)
        {
            if (!Regex.IsMatch(bundleName, @"\A[a-z0-9][a-z0-9_-]*\z"))
                throw new ArgumentException("Invalid bundle name.", nameof(bundleName));
            var plan = new PrefabPlan(scene, target);
            var root = scene.Roots.Single();
            if (!Regex.IsMatch(root.Name, @"\A[A-Za-z0-9_-]+\z"))
                throw new ArgumentException("Expected a simple prefab name.");
            if (scene.Nodes.Count != 1 || root.MeshId.Length != 0 || root.StaticFlags != 0 || root.Tag != "Untagged")
                throw new NotSupportedException("Only a single untagged Transform without static flags is supported.");
            var ids = plan.Nodes[root.Id];
            using var data = new MemoryStream();
            using var body = new BinaryWriter(data, Encoding.UTF8, true);
            var offsets = new long[3];
            var sizes = new int[3];

            void Record(int index, Action encode)
            {
                Align(body, 8);
                offsets[index] = data.Position;
                encode();
                sizes[index] = checked((int)(data.Position - offsets[index]));
            }

            Record(0, () =>
            {
                Text(body, bundleName);
                body.Write(2); // Preload table
                Reference(body, ids.GameObject);
                Reference(body, ids.Transform);
                body.Write(1); // Container
                Text(body, $"assets/{root.Name.ToLowerInvariant()}.prefab");
                body.Write(0);
                body.Write(2);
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
            Record(1, () =>
            {
                body.Write(1);
                Reference(body, ids.Transform);
                body.Write(root.Layer);
                Text(body, root.Name);
                body.Write((ushort)0);
                body.Write(root.Active);
            });
            Record(2, () =>
            {
                Reference(body, ids.GameObject);
                var q = root.LocalRotation;
                body.Write(q.X); body.Write(q.Y); body.Write(q.Z); body.Write(q.W);
                Vector(body, root.LocalPosition);
                Vector(body, root.LocalScale);
                body.Write(0); // Child count
                Reference(body, 0);
            });
            var file = SerializedFile(plan, ids, offsets, sizes, data);
            UnityFsWriter.Write(output, Guid.NewGuid(), file, compression);
        }

        static byte[] SerializedFile(PrefabPlan plan, NodeReferences ids, long[] offsets, int[] sizes, MemoryStream data)
        {
            using var file = new MemoryStream();
            using var writer = new BinaryWriter(file, Encoding.UTF8, true);
            const int header = 48;
            writer.Write(new byte[header]);
            writer.Write(Encoding.ASCII.GetBytes(plan.UnityVersion + "\0"));
            writer.Write(plan.Target == BundleTarget.StandaloneWindows64 ? 19 : 24);
            writer.Write(true); // Embedded type trees
            writer.Write(3);
            foreach (int classId in new[] { 142, 1, 4 })
            {
                writer.Write(classId);
                writer.Write(false);
                writer.Write((short)-1);
                writer.Write(new byte[16]);
                TypeTree.Write(writer, classId);
            }
            var paths = new[] { plan.BundleId, ids.GameObject, ids.Transform };
            writer.Write(paths.Length);
            for (int i = 0; i < paths.Length; i++)
            {
                Align(writer, 4);
                writer.Write(paths[i]);
                writer.Write(offsets[i]);
                writer.Write(sizes[i]);
                writer.Write(i);
            }
            writer.Write(0); // Scripts
            writer.Write(0); // External files
            writer.Write(0); // Referenced types
            writer.Write((byte)0); // User information
            int metadataLength = checked((int)file.Position - header);
            Align(writer, 16);
            long start = file.Position;
            data.WriteTo(file);
            var bytes = file.ToArray();
            // SerializedFile v22 extended header is big-endian, metadata and records are little-endian.
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), 22);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), metadataLength);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(24), bytes.Length);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(32), start);
            return bytes;
        }

        static void Reference(BinaryWriter w, long id)
        {
            w.Write(0); // Same file
            w.Write(id);
        }

        static void Vector(BinaryWriter w, Vector3 v)
        {
            w.Write(v.X); w.Write(v.Y); w.Write(v.Z);
        }

        static void Text(BinaryWriter w, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            w.Write(bytes.Length);
            w.Write(bytes);
            Align(w, 4);
        }

        static void Align(BinaryWriter w, int boundary)
        {
            while (w.BaseStream.Position % boundary != 0) w.Write((byte)0);
        }
    }
}
