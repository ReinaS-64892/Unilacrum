// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;
using VRC.SDK3.Avatars.Components;

// Deterministic mono and stereo impulses, only for testing sample boundaries.
public static class AudioSample
{
    const int Frames = 4801;
    const int Rate = 48000;
    const int MonoFrames = 16907; // spans two GetData capture blocks
    const int MonoRate = 22050;
    static short Value(int frame, int channel) =>
        (short)(frame % 97 < 4 ? (channel == 0 ? 12000 : -7000) * (4 - frame % 97) / 4 : 0);

    static AudioClip Impulses(string path, int channels, int rate, int frames)
    {
        int bytes = frames * channels * 2;
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write("RIFF".ToCharArray());
            file.Write(36 + bytes);
            file.Write("WAVEfmt ".ToCharArray());
            file.Write(16);
            file.Write((short)1);
            file.Write((short)channels);
            file.Write(rate);
            file.Write(rate * channels * 2);
            file.Write((short)(channels * 2));
            file.Write((short)16);
            file.Write("data".ToCharArray());
            file.Write(bytes);
            for (int i = 0; i < frames; i++)
                for (int c = 0; c < channels; c++) file.Write(Value(i, c));
        }
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var importer = (AudioImporter)AssetImporter.GetAtPath(path);
        var settings = importer.defaultSampleSettings;
        settings.compressionFormat = AudioCompressionFormat.PCM;
        settings.loadType = AudioClipLoadType.DecompressOnLoad;
        settings.preloadAudioData = true;
        importer.defaultSampleSettings = settings;
        importer.loadInBackground = true;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<AudioClip>(path);
    }

    public static void Create(Transform root)
    {
        var clip = Impulses("Assets/Impulse.wav", 2, Rate, Frames);
        var obj = new GameObject("Sound");
        obj.transform.SetParent(root, false);
        var audio = obj.AddComponent<AudioSource>();
        audio.clip = clip;
        audio.loop = true;
        audio.playOnAwake = false;
        audio.volume = .375f;
        audio.pitch = .75f;
        audio.spatialBlend = 1;
        audio.minDistance = 1;
        audio.maxDistance = 8;
        var spatial = obj.AddComponent<VRCSpatialAudioSource>();
        spatial.Gain = 3;
        spatial.Near = 1;
        spatial.Far = 8;
        spatial.VolumetricRadius = .125f;
        var other = new GameObject("SharedSound");
        other.transform.SetParent(root, false);
        var shared = other.AddComponent<AudioSource>();
        shared.clip = clip;
        shared.playOnAwake = false;
        other.SetActive(false);
        var separate = new GameObject("MonoSound");
        separate.transform.SetParent(root, false);
        var mono = separate.AddComponent<AudioSource>();
        mono.clip = Impulses("Assets/MonoImpulse.wav", 1, MonoRate, MonoFrames);
        mono.playOnAwake = false;
        mono.SetCustomCurve(AudioSourceCurveType.CustomRolloff, AnimationCurve.Linear(0, 1, 1, 0));
        mono.rolloffMode = AudioRolloffMode.Custom;
    }

    public static async Task Verify(GameObject root)
    {
        var source = root.transform.Find("Sound").GetComponent<AudioSource>();
        var shared = root.transform.Find("SharedSound").GetComponent<AudioSource>();
        var spatial = source.GetComponent<VRCSpatialAudioSource>();
        var clip = source.clip;
        if (!clip || clip != shared.clip || shared.gameObject.activeSelf || source.playOnAwake || !source.loop ||
            !source.enabled || source.volume != .375f || source.pitch != .75f || source.spatialBlend != 1 ||
            !spatial || spatial.Gain != 3 || spatial.Near != 1 || spatial.Far != 8 || spatial.VolumetricRadius != .125f)
            throw new InvalidDataException("Audio source or spatial settings changed.");
        var mono = root.transform.Find("MonoSound").GetComponent<AudioSource>();
        if (!mono.clip || mono.clip == clip || mono.rolloffMode != AudioRolloffMode.Custom ||
            mono.GetCustomCurve(AudioSourceCurveType.CustomRolloff).Evaluate(.75f) != .25f)
            throw new InvalidDataException("Incorrect second audio resource or rolloff curve.");
        await Samples(clip, 2, Rate, Frames);
        await Samples(mono.clip, 1, MonoRate, MonoFrames);
        Debug.Log("HUMANOID_AUDIO_OK");
    }

    static async Task Samples(AudioClip clip, int channels, int rate, int frames)
    {
        if (clip.channels != channels || clip.frequency != rate || clip.samples != frames)
            throw new InvalidDataException("Incorrect channel count, clip length or frequency.");
        if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
        var deadline = EditorApplication.timeSinceStartup + 20;
        while (clip.loadState == AudioDataLoadState.Loading && EditorApplication.timeSinceStartup < deadline)
            await Task.Yield();
        var samples = new float[frames * channels];
        if (clip.loadState != AudioDataLoadState.Loaded || !clip.GetData(samples, 0))
            throw new InvalidDataException($"Cannot read the reloaded audio clip ({clip.loadState}).");
        for (int i = 0; i < samples.Length; i++)
        {
            float expected = Value(i / channels, i % channels) / 32768f;
            if (!float.IsFinite(samples[i]) || Mathf.Abs(samples[i] - expected) > .0001f)
                throw new InvalidDataException($"Sample {i} was {samples[i]}, expected {expected}.");
        }
    }
}
