using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class AudioBundleTests
{
    static ObjectSnapshot Clip(int index, int channels = 2, int rate = 48000, int bytes = 400) =>
        new("AvatarAudio." + index, "AudioClip", [
            F.Scalar("name", "string", "Sample"), F.Scalar("channels", "int", channels),
            F.Scalar("frequency", "int", rate), F.Scalar("pcm16", "bytes", new byte[bytes])
        ]);

    [Fact]
    public void AudioReferencesShareClipsAndHaveTheirOwnResourceNamespace()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        root.AddSnapshot(Clip(0));
        root.AddSnapshot(Clip(1, 1, 44100));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        long Resolve(string type, string clip) =>
            plan.Components.Resolve(plan, F.Reference("m_Resource", "PPtr<" + type + ">", clip));
        Assert.Equal(2, plan.Audio.Count);
        Assert.Equal(Resolve("AudioResource", "AvatarAudio.0"), Resolve("AudioClip", "AvatarAudio.0"));
        Assert.NotEqual(Resolve("AudioResource", "AvatarAudio.0"), Resolve("AudioResource", "AvatarAudio.1"));
        Assert.Equal(0, Resolve("AudioResource", ""));
        Assert.Throws<InvalidDataException>(() => Resolve("AudioResource", root.Id));
        Assert.Throws<InvalidDataException>(() => Resolve("Mesh", "AvatarAudio.0"));
    }

    [Fact]
    public void PacksWholeSingleSoundBanksAtAlignedOffsets()
    {
        using var metadata = new MemoryStream();
        using var data = new MemoryStream();
        using var body = new BinaryWriter(metadata);
        using var resources = new BinaryWriter(data);
        new AudioAsset(Clip(0, 2, 48000, 68), 3).Write(body, resources, Guid.Empty);
        Assert.Equal(96 + 96, data.Length);
        new AudioAsset(Clip(1, 1, 32001, 30), 4).Write(body, resources, Guid.Empty);
        Assert.Equal(192 + 96 + 32, data.Length);
        using var output = new MemoryStream();
        UnityFsWriter.Write(output, Guid.Empty, metadata.ToArray(), BundleCompression.None, data.ToArray());
        // Two blocks and two directory entries with aligned header and table.
        Assert.Equal(64 + 176 + metadata.Length + data.Length, output.Length);
    }

    [Fact]
    public void RejectsPartialFramesUnsupportedChannelsAndInvalidRates()
    {
        Assert.Throws<InvalidDataException>(() => new AudioAsset(Clip(0, bytes: 0), 3));
        Assert.Throws<InvalidDataException>(() => new AudioAsset(Clip(0, bytes: 6), 3));
        Assert.Throws<NotSupportedException>(() => new AudioAsset(Clip(0, 8), 3));
        Assert.Throws<NotSupportedException>(() => new AudioAsset(Clip(0, rate: 0), 3));
    }
}
