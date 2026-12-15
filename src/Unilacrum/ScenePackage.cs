using System;
using System.IO;
using System.IO.Compression;
using Google.Protobuf;

namespace Unilacrum
{
    public static class ScenePackage
    {
        private const int ManifestLimit = 64 * 1024;
        private const int SceneLimit = 16 * 1024 * 1024;

        // Write a new archive at the current position. Caller owns the stream.
        public static void Write(Stream output, SceneDocument scene)
        {
            scene.Validate();
            CheckSize(scene.Manifest.CalculateSize(), ManifestLimit);
            CheckSize(scene.Data.CalculateSize(), SceneLimit);
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            using (var stream = zip.CreateEntry("manifest.pb").Open()) scene.Manifest.WriteTo(stream);
            using (var stream = zip.CreateEntry("scene.pb").Open()) scene.Data.WriteTo(stream);
        }

        public static SceneDocument Read(Stream input)
        {
            using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count != 2)
                throw new InvalidDataException("Expected only manifest.pb and scene.pb.");
            var manifest = Wire.Manifest.Parser.ParseFrom(Bytes(zip, "manifest.pb", ManifestLimit));
            if (manifest.Kind != "scene" || manifest.Major != 1)
                throw new NotSupportedException($"Unsupported package '{manifest.Kind}' v{manifest.Major}.");
            var data = Wire.Scene.Parser.ParseFrom(Bytes(zip, "scene.pb", SceneLimit));
            var scene = new SceneDocument(manifest, data);
            scene.Validate();
            return scene;
        }

        private static void CheckSize(long length, int limit)
        {
            if (length < 0 || length > limit) throw new InvalidDataException("Invalid entry size.");
        }

        private static byte[] Bytes(ZipArchive zip, string name, int limit)
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"Missing {name}.");
            CheckSize(entry.Length, limit);
            var bytes = new byte[(int)entry.Length];
            using var stream = entry.Open();
            int read = 0;
            while (read < bytes.Length)
            {
                int count = stream.Read(bytes, read, bytes.Length - read);
                if (count == 0) throw new InvalidDataException($"Truncated {name}.");
                read += count;
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException($"Invalid size for {name}.");
            return bytes;
        }
    }
}
