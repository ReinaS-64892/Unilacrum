// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using K4os.Compression.LZ4;

namespace Unilacrum.Prefabs;

// Shared storage for immutable import products. The caller chooses the
// namespace, version and all inputs that affect the serialized value.
internal sealed class ImportCacheEntry
{
    const int Block = 1 << 20, Limit = 1 << 30;
    readonly string path;
    readonly byte[] key;

    internal ImportCacheEntry(string directory, string settings, byte[] digest)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(settings));
        hash.AppendData(digest);
        key = hash.GetHashAndReset();
        path = Path.Combine(directory, Convert.ToHexString(key));
    }

    internal static string? UserCache
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dir = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Caches")
                : Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            if (!Path.IsPathFullyQualified(dir ?? "")) dir = Path.Combine(home, ".cache");
            return dir != null && Path.IsPathFullyQualified(dir) ? dir : null;
        }
    }

    // Independent LZ4 blocks keep temporary storage bounded even for 8K images.
    // A failed read may have written part of the buffer; callers must fully refill it.
    internal bool Read(Span<byte> buffer) => Read(buffer, out _, false);
    internal byte[]? Read(int? expectedSize = null) => Read(default, out var result, true, expectedSize) ? result : null;
    bool Read(Span<byte> buffer, out byte[]? result, bool allocate, int? expectedSize = null)
    {
        result = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new BinaryReader(stream);
            int size = reader.ReadInt32();
            if (expectedSize.HasValue && expectedSize.Value != size) return false;
            if (size <= 0 || size > Limit || (!allocate && size != buffer.Length) || size > stream.Length * 256) return false;
            if (allocate) buffer = result = new byte[size];
            var temp = ArrayPool<byte>.Shared.Rent(LZ4Codec.MaximumOutputSize(Math.Min(Block, size)));
            try
            {
                for (int offset = 0; offset < size; offset += Block)
                {
                    var dest = buffer.Slice(offset, Math.Min(Block, size - offset));
                    int n = reader.ReadInt32();
                    if (n <= 0 || n > LZ4Codec.MaximumOutputSize(dest.Length)) return false;
                    stream.ReadExactly(temp.AsSpan(0, n));
                    if (LZ4Codec.Decode(temp.AsSpan(0, n), dest) != dest.Length) return false;
                }
                return reader.ReadBytes(32).AsSpan().SequenceEqual(Checksum(buffer)) && stream.Position == stream.Length;
            }
            finally { ArrayPool<byte>.Shared.Return(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    byte[] Checksum(ReadOnlySpan<byte> data)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(key);
        hash.AppendData(data);
        return hash.GetHashAndReset();
    }

    internal void Write(ReadOnlySpan<byte> data)
    {
        if (data.Length is 0 or > Limit) return;
        string tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            string dir = Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
            else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                using (var writer = new BinaryWriter(File.Open(tmp, FileMode.CreateNew, FileAccess.Write)))
                {
                    writer.Write(data.Length);
                    var temp = ArrayPool<byte>.Shared.Rent(LZ4Codec.MaximumOutputSize(Math.Min(Block, data.Length)));
                    try
                    {
                        for (int offset = 0; offset < data.Length; offset += Block)
                        {
                            int n = LZ4Codec.Encode(data.Slice(offset, Math.Min(Block, data.Length - offset)), temp);
                            if (n <= 0) return;
                            writer.Write(n);
                            writer.Write(temp, 0, n);
                        }
                    }
                    finally { ArrayPool<byte>.Shared.Return(temp); }
                    writer.Write(Checksum(data));
                }
                File.Move(tmp, path, true);
            }
            finally { File.Delete(tmp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
