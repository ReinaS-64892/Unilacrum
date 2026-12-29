// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.IO.Compression;
using Google.Protobuf;

namespace Unilacrum
{
    public static class ScenePackage
    {
        private const int ManifestLimit = 64 * 1024;
        public const int DefaultSceneLimit = 16 * 1024 * 1024;
        public const int LargeSceneLimit = 128 * 1024 * 1024;
        public const int AvatarSceneLimit = 256 * 1024 * 1024;
        // Explicit opt-in for build intermediates with uncompressed RGBA mip chains.
        public const int ExtendedAvatarSceneLimit = 1024 * 1024 * 1024;

        private static void ValidateLimit(int sceneLimit)
        {
            if (sceneLimit <= 0 || sceneLimit > ExtendedAvatarSceneLimit)
                throw new ArgumentOutOfRangeException(nameof(sceneLimit));
        }

        // Write a new archive at the current position. Caller owns the stream.
        public static void Write(Stream output, SceneDocument scene) => Write(output, scene, DefaultSceneLimit);

        public static void Write(Stream output, SceneDocument scene, int sceneLimit)
        {
            ValidateLimit(sceneLimit);
            scene.Validate();
            CheckSize(scene.Manifest.CalculateSize(), ManifestLimit);
            CheckSize(scene.Data.CalculateSize(), sceneLimit);
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            using (var stream = zip.CreateEntry("manifest.pb").Open()) scene.Manifest.WriteTo(stream);
            using (var stream = zip.CreateEntry("scene.pb").Open()) scene.Data.WriteTo(stream);
        }

        public static SceneDocument Read(Stream input) => Read(input, DefaultSceneLimit);

        public static SceneDocument Read(Stream input, int sceneLimit)
        {
            ValidateLimit(sceneLimit);
            using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count != 2)
                throw new InvalidDataException("Expected only manifest.pb and scene.pb.");
            var manifest = Parse(zip, "manifest.pb", ManifestLimit, Wire.Manifest.Parser);
            if (manifest.Kind != "scene" || manifest.Major != 1)
                throw new NotSupportedException($"Unsupported package '{manifest.Kind}' v{manifest.Major}.");
            var data = Parse(zip, "scene.pb", sceneLimit, Wire.Scene.Parser);
            var scene = new SceneDocument(manifest, data);
            scene.Validate();
            return scene;
        }

        private static void CheckSize(long length, int limit)
        {
            if (length < 0 || length > limit) throw new InvalidDataException($"Invalid entry size ({length} bytes, limit {limit}).");
        }

        private static T Parse<T>(ZipArchive zip, string name, int limit, MessageParser<T> parser) where T : IMessage<T>
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"Missing {name}.");
            CheckSize(entry.Length, limit);
            // .NET 10 can report EOF immediately for a declared zero length.
            // Empty data always has CRC32 zero, even when deflated to nonzero bytes.
            if (entry.Length == 0 && entry.Crc32 != 0)
                throw new InvalidDataException($"Nonzero CRC32 for empty {name}.");
            // Parse directly from the bounded entry instead of retaining a
            // second full copy of the uncompressed scene during decoding.
            using var stream = entry.Open();
            using var reader = new EntryReader(stream, entry.Length);
            using var input = CodedInputStream.CreateWithLimits(reader, Math.Max(1, (int)entry.Length), 100);
            var message = parser.ParseFrom(input);
            if (!input.IsAtEnd || reader.Position != entry.Length || stream.ReadByte() != -1)
                throw new InvalidDataException($"Invalid size for {name}.");
            return message;
        }

        // A deflated entry cannot report its position. Count the bytes pulled
        // by protobuf and stop at the declared length, even for a malformed ZIP.
        private sealed class EntryReader : Stream
        {
            private readonly Stream input;
            private long read;
            public EntryReader(Stream input, long length) => (this.input, Length) = (input, length);
            public override long Length { get; }
            public override long Position { get => read; set => throw new NotSupportedException(); }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
            public override int Read(Span<byte> buffer)
            {
                if (read == Length || buffer.IsEmpty) return 0;
                int count = input.Read(buffer.Slice(0, (int)Math.Min(buffer.Length, Length - read)));
                if (count == 0) throw new InvalidDataException("Truncated scene package entry.");
                read += count;
                return count;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
