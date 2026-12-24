using System;
using System.Buffers.Binary;
using System.IO;
using System.Collections.Generic;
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
            var nodes = scene.Nodes.OrderBy(n => plan.Nodes[n.Id].GameObject).ToArray();
            var children = scene.Nodes.ToLookup(n => n.ParentId);
            if (nodes.Any(n => n.MeshId.Length != 0 || n.StaticFlags != 0))
                throw new NotSupportedException("Mesh and static flag export are unsupported.");
            var ids = plan.Nodes[root.Id];
            using var data = new MemoryStream();
            using var body = new BinaryWriter(data, Encoding.UTF8, true);
            var records = new List<RecordInfo>();

            void Record(long path, int type, Action encode)
            {
                Align(body, 8);
                long offset = data.Position;
                encode();
                records.Add(new RecordInfo(path, type, offset, checked((int)(data.Position - offset))));
            }

            Record(plan.BundleId, 0, () =>
            {
                Text(body, bundleName);
                body.Write(checked(nodes.Length * 2)); // Preload table
                foreach (var node in nodes)
                {
                    var item = plan.Nodes[node.Id];
                    Reference(body, item.GameObject);
                    Reference(body, item.Transform);
                }
                body.Write(1); // Container
                Text(body, $"assets/{root.Name.ToLowerInvariant()}.prefab");
                body.Write(0);
                body.Write(nodes.Length * 2);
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
            foreach (var node in nodes)
            {
                var item = plan.Nodes[node.Id];
                Record(item.GameObject, 1, () =>
                {
                    body.Write(1);
                    Reference(body, item.Transform);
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
                Record(item.Transform, 2, () =>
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
            }
            var file = SerializedFile(plan, records, data);
            UnityFsWriter.Write(output, Guid.NewGuid(), file, compression);
        }

        private readonly struct RecordInfo
        {
            public readonly long Path, Offset;
            public readonly int Type, Size;

            public RecordInfo(long path, int type, long offset, int size)
                => (Path, Type, Offset, Size) = (path, type, offset, size);
        }

        static byte[] SerializedFile(PrefabPlan plan, List<RecordInfo> records, MemoryStream data)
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
            writer.Write(records.Count);
            foreach (var record in records)
            {
                Align(writer, 4);
                writer.Write(record.Path);
                writer.Write(record.Offset);
                writer.Write(record.Size);
                writer.Write(record.Type);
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
