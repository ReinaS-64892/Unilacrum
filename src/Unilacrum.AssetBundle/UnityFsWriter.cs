using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using K4os.Compression.LZ4;

namespace Unilacrum.AssetBundle
{
    // Single-node envelope. The input comes from the prefab
    // SerializedFile encoder. No Bundle or archive input is accepted.
    internal static class UnityFsWriter
    {
        internal const int ChunkSize = 128 * 1024;
        const int CombinedDirectory = 0x40;
        const int AlignData = 0x200;
        const int SerializedNode = 4;

        public static void Write(Stream output, Guid archiveId, ReadOnlySpan<byte> serializedFile,
            BundleCompression compression)
        {
            if (serializedFile.IsEmpty) throw new ArgumentException("Empty serialized file.");
            if (compression is not (BundleCompression.None or BundleCompression.Lz4 or BundleCompression.Lz4HC))
                throw new ArgumentOutOfRangeException(nameof(compression));
            if (!output.CanWrite || (output.CanSeek && (output.Position != 0 || output.Length != 0)))
                throw new ArgumentException("Expected a fresh writable stream.", nameof(output));

            using var table = new MemoryStream();
            using var data = new MemoryStream();
            var info = new BigEndian(table);
            table.Write(new byte[16]); // No content hash supplied in this experimental profile.
            info.Int32(1 + (serializedFile.Length - 1) / ChunkSize);
            bool highCompression = compression == BundleCompression.Lz4HC;
            var level = highCompression ? LZ4Level.L09_HC : LZ4Level.L00_FAST;
            ushort blockFormat = highCompression ? (ushort)3 : (ushort)2;
            var scratch = compression != BundleCompression.None
                ? new byte[LZ4Codec.MaximumOutputSize(ChunkSize)] : Array.Empty<byte>();
            var remaining = serializedFile;
            while (!remaining.IsEmpty)
            {
                var block = remaining.Slice(0, Math.Min(remaining.Length, ChunkSize));
                remaining = remaining.Slice(block.Length);
                int size = scratch.Length == 0 ? 0 : LZ4Codec.Encode(block, scratch, level);
                bool compressed = size > 0 && size < block.Length;
                info.Int32(block.Length);
                info.Int32(compressed ? size : block.Length);
                info.UInt16(compressed ? blockFormat : (ushort)0);
                data.Write(compressed ? scratch.AsSpan(0, size) : block);
            }
            info.Int32(1);
            info.Int64(0);
            info.Int64(serializedFile.Length);
            info.Int32(SerializedNode);
            info.String("CAB-" + archiveId.ToString("N"));

            int tableSize = checked((int)table.Length);
            int tableCompression = 0;
            if (highCompression)
            {
                var packed = new byte[LZ4Codec.MaximumOutputSize(tableSize)];
                int written = LZ4Codec.Encode(table.GetBuffer().AsSpan(0, tableSize), packed, LZ4Level.L09_HC);
                if (written > 0 && written < tableSize)
                {
                    table.SetLength(0);
                    table.Write(packed, 0, written);
                    tableCompression = 3;
                }
            }

            using var header = new MemoryStream();
            var fields = new BigEndian(header);
            fields.String("UnityFS");
            fields.Int32(8);
            fields.String("5.x.x");
            fields.String(PrefabPlan.Version);
            // Total size (8), two table lengths (4 each) and flags (4).
            long total = Align16(header.Length + 20) + Align16(table.Length) + data.Length;
            fields.Int64(total);
            fields.Int32(checked((int)table.Length));
            fields.Int32(tableSize);
            fields.Int32(CombinedDirectory | AlignData | tableCompression);
            header.SetLength(Align16(header.Length));
            table.SetLength(Align16(table.Length));
            header.WriteTo(output);
            table.WriteTo(output);
            data.WriteTo(output);
        }

        static long Align16(long value) => (value + 15) & ~15L;

        sealed class BigEndian
        {
            readonly Stream stream;
            readonly byte[] buffer = new byte[8];
            public BigEndian(Stream stream) => this.stream = stream;

            public void UInt16(ushort value)
            {
                BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
                stream.Write(buffer, 0, 2);
            }

            public void Int32(int value)
            {
                BinaryPrimitives.WriteInt32BigEndian(buffer, value);
                stream.Write(buffer, 0, 4);
            }

            public void Int64(long value)
            {
                BinaryPrimitives.WriteInt64BigEndian(buffer, value);
                stream.Write(buffer, 0, 8);
            }

            public void String(string value)
            {
                stream.Write(Encoding.UTF8.GetBytes(value));
                stream.WriteByte(0);
            }
        }
    }
}
