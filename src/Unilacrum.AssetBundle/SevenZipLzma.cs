// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;

namespace Unilacrum.AssetBundle
{
    // Use the installed 7-Zip encoder. Only the current writer's payload goes
    // through the pipes. No asset paths, archive files or SDK output are needed.
    internal static class SevenZipLzma
    {
        internal static string? Resolve(string? setting, bool required)
        {
            if (string.IsNullOrEmpty(setting))
            {
                // Never look for an executable in the caller's working directory.
                if (Path.DirectorySeparatorChar == '\\')
                {
                    foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                    {
                        string root = Environment.GetFolderPath(folder);
                        if (!Path.IsPathFullyQualified(root)) continue;
                        string path = Path.Combine(root, "7-Zip", "7z.exe");
                        if (File.Exists(path)) return path;
                    }
                }
                else
                {
                    foreach (string path in new[] { "/usr/bin/7zz", "/usr/bin/7z", "/opt/homebrew/bin/7zz",
                        "/usr/local/bin/7zz", "/usr/local/bin/7z" })
                        if (File.Exists(path)) return path;
                }
            }
            else if (setting != "managed")
            {
                if (!Path.IsPathFullyQualified(setting) || !File.Exists(setting))
                    throw new FileNotFoundException("ULAC_7ZIP must point to an installed 7z or 7zz executable using an absolute path.");
                return setting;
            }
            if (required) throw new FileNotFoundException("7-Zip required. Set ULAC_7ZIP to the full path of 7z or 7zz.");
            return null;
        }

        internal static void Encode(string executable, Stream input, MemoryStream output, BundleCompression compression)
        {
            // ZIP method 14 exposes a single LZMA1 stream with an end marker.
            // -an disables the archive filename. Both directions are binary.
            // Keep a single LZMA1 stream and the 512 KiB dictionary in every mode.
            string tuning = compression switch
            {
                BundleCompression.LzmaFast => "-mx=1 -mfb=32 -mmt=2",
                BundleCompression.LzmaParallel => "-mfb=64 -mmt=2",
                BundleCompression.LzmaAuto or BundleCompression.Lzma7Zip => "-mfb=64 -mmt=off",
                _ => throw new ArgumentOutOfRangeException(nameof(compression))
            };
            var start = new ProcessStartInfo(executable,
                $"a -tzip -mm=LZMA {tuning} -md=512k -siPayload -so -an -bso0 -bsp0")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(executable)
            };
            start.Environment.Clear();
            if (Environment.GetEnvironmentVariable("SystemRoot") is string root) start.Environment["SystemRoot"] = root;
            using var process = Process.Start(start) ?? throw new IOException("Could not start 7-Zip.");
            using var stdin = process.StandardInput.BaseStream;
            using var stdout = process.StandardOutput.BaseStream;
            using var stderr = process.StandardError.BaseStream;
            // Pump both directions concurrently even for inputs larger than a
            // pipe. Discard diagnostics rather than logging arbitrary tool output.
            var pipes = Task.WhenAll(Feed(), Collect(), stderr.CopyToAsync(Stream.Null));
            if (!process.WaitForExit(300_000))
            {
                process.Kill();
                throw new TimeoutException("7-Zip compression timed out.");
            }
            if (Task.WaitAny(new[] { pipes }, 5000) < 0)
                throw new TimeoutException("7-Zip did not close its pipes.");
            if (process.ExitCode != 0 || !pipes.IsCompletedSuccessfully)
                throw new IOException($"7-Zip compression failed (exit {process.ExitCode}). Check ULAC_7ZIP or use managed LZMA.",
                    pipes.Exception?.GetBaseException());
            KeepLzmaStream(output, input.Length);

            async Task Feed()
            {
                try { await input.CopyToAsync(stdin).ConfigureAwait(false); }
                finally { stdin.Close(); } // Deliver EOF before waiting for the encoder.
            }

            async Task Collect()
            {
                var buffer = new byte[65536];
                int count;
                while ((count = await stdout.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                {
                    if (output.Length + count > input.Length * 2 + 65536)
                    {
                        stdout.Close();
                        throw new InvalidDataException("Unexpected 7-Zip output size.");
                    }
                    output.Write(buffer, 0, count);
                }
            }
        }

        // The streaming ZIP header can use ZIP64 placeholders. Read the size
        // from the central directory, never from an end-marker byte search.
        internal static void KeepLzmaStream(MemoryStream output, long originalSize)
        {
            const string error = "Expected one 7-Zip LZMA stream with a 512 KiB dictionary and end marker.";
            long length;
            using (var zip = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true))
            {
                if (zip.Entries.Count != 1 || zip.Entries[0].FullName != "Payload" || zip.Entries[0].Length != originalSize)
                    throw new InvalidDataException(error);
                length = zip.Entries[0].CompressedLength;
            }
            var bytes = output.GetBuffer().AsSpan(0, checked((int)output.Length));
            if (bytes.Length < 30 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x04034b50 ||
                (bytes[6] & 3) != 2 || BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(8)) != 14)
                throw new InvalidDataException(error);
            int offset = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(26)) +
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(28));
            // Skip the two-byte encoder version and two-byte property count.
            if (length <= 9 || length > bytes.Length - offset ||
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset + 2)) != 5 ||
                !bytes.Slice(offset + 4, 5).SequenceEqual(new byte[] { 0x5d, 0, 0, 8, 0 }))
                throw new InvalidDataException(error);
            bytes.Slice(offset + 4, (int)length - 4).CopyTo(bytes);
            output.SetLength(length - 4);
        }
    }
}
