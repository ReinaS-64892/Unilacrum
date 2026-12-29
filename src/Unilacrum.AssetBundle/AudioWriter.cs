// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using static Unilacrum.AssetBundle.TypeTree;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class ComponentLayout
    {
        static Field[] AudioSource() => new[] {
            new Field("UInt8", "m_Enabled", 1, Align | 0x101, source: "bool"),
            Link("OutputAudioMixerGroup", "AudioMixerGroup"), Link("m_audioClip", "AudioClip"),
            Link("m_Resource", "AudioResource"), Bool("m_PlayOnAwake"), Float("m_Volume"), Float("m_Pitch"),
            Bool("Loop", 0), Bool("Mute", 0), Bool("Spatialize", 0), Bool("SpatializePostEffects"),
            Int("Priority"), Float("DopplerLevel"), Float("MinDistance"), Float("MaxDistance"),
            Float("Pan2D"), EnumValue("rolloffMode"), Bool("BypassEffects", 0),
            Bool("BypassListenerEffects", 0), Bool("BypassReverbZones"),
            Curve("rolloffCustomCurve"), Curve("panLevelCustomCurve"), Curve("spreadCustomCurve"),
            Curve("reverbZoneMixCustomCurve")
        };

        static Field[] SpatialAudio() => new[] {
            Float("Gain"), Float("Far"), Float("Near"), Float("VolumetricRadius"),
            AvatarFlag("EnableSpatialization"), AvatarFlag("UseAudioSourceVolumeCurve")
        };
    }

    internal sealed partial class TypeTree
    {
        void AudioClip()
        {
            Text("m_Name", 0x80001);
            foreach (string name in new[] { "m_LoadType", "m_Channels", "m_Frequency", "m_BitsPerSample" })
                Field("int", name, 4);
            Field("float", "m_Length", 4);
            Field("bool", "m_IsTrackerFormat", 1);
            Field("bool", "m_Ambisonic", 1, Align);
            Field("int", "m_SubsoundIndex", 4);
            Field("bool", "m_PreloadAudioData", 1);
            Field("bool", "m_LoadInBackground", 1);
            Field("bool", "m_Legacy3D", 1, Align);
            Field("StreamedResource", "m_Resource", -1, Variable, () =>
            {
                Text("m_Source", 1);
                Field("FileSize", "m_Offset", 8, 1);
                Field("UInt64", "m_Size", 8, 1);
            });
            Field("int", "m_CompressionFormat", 4, Align);
        }
    }

    // Interleaved little-endian PCM in the document. An archive resource can
    // contain multiple independent single-sound banks at aligned offsets.
    internal sealed class AudioAsset
    {
        static readonly int[] Rates = { 4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000 };
        internal readonly long Path;
        readonly string name;
        readonly int channels, frequency, frames, rate;
        readonly ReadOnlyMemory<byte> samples;

        internal AudioAsset(ObjectSnapshot clip, long path)
        {
            Path = path;
            if (clip.TypeName != "AudioClip" || clip.Fields.Count != 4)
                throw new InvalidDataException("Expected an AudioClip with PCM16 samples.");
            T Read<T>(int index, string field, string type)
            {
                var item = clip.Fields[index];
                if (item.Name != field || item.TypeName != type || item.IsReference)
                    throw new InvalidDataException($"Expected {type} {field} on {clip.Key}.");
                return item.GetValue<T>();
            }
            name = Read<string>(0, "name", "string");
            long count = Read<long>(1, "channels", "int");
            long hz = Read<long>(2, "frequency", "int");
            if (count is not (1 or 2) || hz < 4000 || hz > 192000)
                throw new NotSupportedException("Expected mono or stereo audio at 4–192 kHz.");
            channels = (int)count;
            frequency = (int)hz;
            rate = Array.IndexOf(Rates, frequency);
            samples = Read<ReadOnlyMemory<byte>>(3, "pcm16", "bytes");
            frames = samples.Length / (channels * 2);
            if (frames == 0 || frames >= 1 << 30 || samples.Length % (channels * 2) != 0)
                throw new InvalidDataException("Expected complete PCM16 sample frames.");
        }

        internal void Write(BinaryWriter body, BinaryWriter resources, Guid archive)
        {
            long start = resources.BaseStream.Position;
            // Unity reserves eight silent PCM16 frames before rounding the
            // bank up to 32 bytes. The subsound length excludes this tail.
            const int tailFrames = 8;
            int dataSize = checked((samples.Length + tailFrames * channels * sizeof(short) + 31) & ~31);
            // FSB5 hashes the unpadded subsound header (including any
            // frequency chunk), followed by the fixed header with both IDs
            // zeroed. Construct the two parts once in their on-disk order.
            const int fixedSize = 60;
            using var buffer = new MemoryStream(96);
            using var header = new BinaryWriter(buffer);
            header.Write(0x35425346); // FSB5
            header.Write(1); // format version
            header.Write(1); // one subsound
            header.Write(36); // sample header including padding
            header.Write(0); // no name table
            header.Write(dataSize);
            header.Write(2); // signed 16-bit PCM
            header.Write(0L);
            header.Write(new byte[24]);
            int flags = (channels - 1) << 5;
            header.Write(flags | (rate < 0 ? 1 : rate << 1));
            header.Write((uint)frames << 2);
            if (rate < 0)
            {
                header.Write((2 << 25) | (4 << 1)); // explicit sample frequency
                header.Write(frequency);
            }
            byte[] bytes = buffer.GetBuffer();
            int length = (int)buffer.Length;
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            md5.AppendData(bytes, fixedSize, length - fixedSize);
            md5.AppendData(bytes, 0, fixedSize);
            md5.GetHashAndReset().CopyTo(bytes, 44);
            md5.AppendData(Encoding.UTF8.GetBytes(name));
            Array.Copy(md5.GetHashAndReset(), 0, bytes, 36, 8);
            resources.Write(bytes, 0, length);
            PrefabBundleWriter.Align(resources, 32);
            resources.Write(samples.Span);
            resources.Write(new byte[dataSize - samples.Length]);

            PrefabBundleWriter.Text(body, name);
            body.Write(0); // decompress on load
            body.Write(channels);
            body.Write(frequency);
            body.Write(16);
            body.Write((float)frames / frequency);
            body.Write(0); // no tracker or ambisonic data
            body.Write(0); // first subsound
            body.Write(0x10101); // preload, background, legacy 3D
            PrefabBundleWriter.Text(body, $"archive:/{UnityFsWriter.ArchiveName(archive)}/{UnityFsWriter.ResourceName(archive)}");
            body.Write(start);
            body.Write(resources.BaseStream.Position - start);
            body.Write(0); // PCM
        }
    }
}
