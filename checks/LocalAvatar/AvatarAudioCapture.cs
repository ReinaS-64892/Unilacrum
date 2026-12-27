// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using Unilacrum;
using F = Unilacrum.SnapshotField;

// Request audio while the SDK still owns the processed avatar. Streaming and
// compressed-in-memory clips do not support GetData on the imported samples.
public sealed class AvatarAudioCapture
{
    readonly Dictionary<AudioClip, string> clips = new Dictionary<AudioClip, string>();
    internal IReadOnlyDictionary<AudioClip, string> Clips => clips;

    public string Key(AudioClip clip)
    {
        if (clips.TryGetValue(clip, out var key)) return key;
        if (clip.loadType != AudioClipLoadType.DecompressOnLoad || clip.ambisonic || clip.channels is not (1 or 2))
            throw new NotSupportedException("Expected mono or stereo audio imported with Decompress On Load.");
        if (clip.loadState == AudioDataLoadState.Unloaded && !clip.LoadAudioData())
            throw new InvalidDataException("Cannot start loading audio samples.");
        key = "AvatarAudio." + clips.Count;
        clips.Add(clip, key);
        return key;
    }

    public async Task Save(SceneNode root)
    {
        foreach (var item in clips)
        {
            var clip = item.Key;
            var limit = DateTime.UtcNow.AddSeconds(60);
            while (clip && clip.loadState == AudioDataLoadState.Loading && DateTime.UtcNow < limit)
                await Task.Yield();
            if (!clip || clip.loadState != AudioDataLoadState.Loaded)
                throw new InvalidDataException("Audio data was unavailable after the SDK build.");
            int count = checked(clip.samples * clip.channels);
            var pcm = new byte[checked(count * 2)];
            // Use whole interleaved frames. GetData wraps at the end of a clip.
            var block = new float[Math.Min(count, 16384)];
            for (int offset = 0; offset < count; offset += block.Length)
            {
                if (count - offset < block.Length) block = new float[count - offset];
                if (!clip.GetData(block, offset / clip.channels))
                    throw new InvalidDataException("Cannot read imported audio samples.");
                for (int i = 0; i < block.Length; i++)
                {
                    if (!float.IsFinite(block[i])) throw new InvalidDataException("Invalid audio sample.");
                    var sample = (short)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp(block[i], -1, 1) * 32768), -32768, 32767);
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * (offset + i)), sample);
                }
            }
            root.AddSnapshot(new ObjectSnapshot(item.Value, "AudioClip", new[] {
                F.Scalar("name", "string", clip.name), F.Scalar("channels", "int", clip.channels),
                F.Scalar("frequency", "int", clip.frequency), F.Scalar("pcm16", "bytes", pcm)
            }));
            AvatarCapture.Detail($"ULAC_AUDIO frames={clip.samples} rate={clip.frequency} channels={clip.channels}");
        }
    }
}
