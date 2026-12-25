using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;
using VRC.SDK3.Avatars.Components;

// Short, deterministic stereo impulses, only for testing sample boundaries.
public static class AudioSample
{
    const int Frames = 4801;
    const int Rate = 48000;
    static short Value(int frame, int channel) =>
        (short)(frame % 97 < 4 ? (channel == 0 ? 12000 : -7000) * (4 - frame % 97) / 4 : 0);

    public static void Create(Transform root)
    {
        const string path = "Assets/Impulse.wav";
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write("RIFF".ToCharArray());
            file.Write(36 + Frames * 4);
            file.Write("WAVEfmt ".ToCharArray());
            file.Write(16);
            file.Write((short)1);
            file.Write((short)2);
            file.Write(Rate);
            file.Write(Rate * 4);
            file.Write((short)4);
            file.Write((short)16);
            file.Write("data".ToCharArray());
            file.Write(Frames * 4);
            for (int i = 0; i < Frames; i++)
            {
                file.Write(Value(i, 0));
                file.Write(Value(i, 1));
            }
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
        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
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
        if (clip.channels != 2 || clip.frequency != Rate || clip.samples != Frames)
            throw new InvalidDataException("Incorrect stereo clip length or frequency.");
        if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
        var deadline = EditorApplication.timeSinceStartup + 20;
        while (clip.loadState == AudioDataLoadState.Loading && EditorApplication.timeSinceStartup < deadline)
            await Task.Yield();
        var samples = new float[Frames * 2];
        if (clip.loadState != AudioDataLoadState.Loaded || !clip.GetData(samples, 0))
            throw new InvalidDataException($"Cannot read the reloaded audio clip ({clip.loadState}).");
        for (int i = 0; i < samples.Length; i++)
        {
            float expected = Value(i / 2, i % 2) / 32768f;
            if (!float.IsFinite(samples[i]) || Mathf.Abs(samples[i] - expected) > .0001f)
                throw new InvalidDataException($"Sample {i} was {samples[i]}, expected {expected}.");
        }
        Debug.Log("HUMANOID_AUDIO_OK");
    }
}
