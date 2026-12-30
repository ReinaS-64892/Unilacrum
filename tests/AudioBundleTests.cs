// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class AudioBundleTests
{
    static ObjectSnapshot Clip(int index, int channels = 2, int rate = 48000, int bytes = 400, byte[] samples = null, string name = "Sample") =>
        new("AvatarAudio." + index, "AudioClip", [
            F.Scalar("name", "string", name), F.Scalar("channels", "int", channels),
            F.Scalar("frequency", "int", rate), F.Scalar("pcm16", "bytes", samples ?? new byte[bytes])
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
        Assert.Equal(Resolve("AudioResource", "AvatarAudio.0"), Resolve("$AudioClip", "AvatarAudio.0"));
        Assert.Equal(0, Resolve("$AudioClip", ""));
        Assert.Throws<InvalidDataException>(() => Resolve("$AudioClip", "AvatarAudio.missing"));
        Assert.Throws<InvalidDataException>(() => Resolve("$AudioSource", "AvatarAudio.0"));
        Assert.NotEqual(Resolve("AudioResource", "AvatarAudio.0"), Resolve("AudioResource", "AvatarAudio.1"));
        Assert.Equal(0, Resolve("AudioResource", ""));
        Assert.Throws<InvalidDataException>(() => Resolve("AudioResource", root.Id));
        Assert.Throws<InvalidDataException>(() => Resolve("Mesh", "AvatarAudio.0"));
    }

    [Fact]
    public void BankIdTracksNameAndFormatIndependently()
    {
        static byte[] Id(string name, int rate = 44100)
        {
            using var body = new BinaryWriter(Stream.Null);
            using var data = new MemoryStream();
            using var output = new BinaryWriter(data);
            new AudioAsset(Clip(0, 1, rate, 8820, name: name), 1).Write(body, output, Guid.NewGuid());
            return data.ToArray()[36..60];
        }
        var id = Id("音A");
        Assert.Equal("2B984D5EB79F887E", Convert.ToHexString(id[..8]));
        Assert.Equal("6C206472310C9041FDFEB21B8F28D1A1", Convert.ToHexString(id[8..]));
        Assert.Equal("C7B887F7EF9F213D99D3BC3FE1714A91", Convert.ToHexString(Id("a", 32001)[8..]));
        Assert.Equal("6ADC7DFE0C197C571899E1EBB5EEA774", Convert.ToHexString(Id("b", 12345)[8..]));
        Assert.Equal("20A77DC1D8EDBF00DA01515107DBA86E", Convert.ToHexString(Id("音A", 48001)[8..]));
        Assert.Equal(id, Id("音A"));
        Assert.Equal(id[8..], Id("a")[8..]);
        Assert.NotEqual(id[8..], Id("音A", 48000)[8..]);
    }

    [Fact]
    public void PacksWholeSingleSoundBanksAtAlignedOffsets()
    {
        using var metadata = new MemoryStream();
        using var data = new MemoryStream();
        using var body = new BinaryWriter(metadata);
        using var resources = new BinaryWriter(data);
        new AudioAsset(Clip(0, 2, 48000, 68), 3).Write(body, resources, Guid.Empty);
        Assert.Equal(96 + 128, data.Length);
        new AudioAsset(Clip(1, 1, 32001, 30), 4).Write(body, resources, Guid.Empty);
        Assert.Equal(224 + 96 + 64, data.Length);
        using var output = new MemoryStream();
        UnityFsWriter.Write(output, Guid.Empty, metadata.ToArray(), BundleCompression.None, data.ToArray());
        // Two blocks and two directory entries with aligned header and table.
        Assert.Equal(64 + 176 + metadata.Length + data.Length, output.Length);
    }

    [Theory]
    [InlineData(1, 4096, 32)]
    [InlineData(1, 4097, 30)]
    [InlineData(1, 4104, 16)]
    [InlineData(1, 4105, 46)]
    [InlineData(1, 16907, 42)]
    [InlineData(2, 4096, 32)]
    [InlineData(2, 4097, 60)]
    [InlineData(2, 4801, 60)]
    public void AudioBankKeepsEightSilentFramesOutsideThePlaybackLength(int channels, int frames, int padding)
    {
        int bytes = frames * channels * sizeof(short);
        var samples = new byte[bytes];
        samples[^1] = 123;
        var clip = Clip(0, channels, samples: samples);
        using var metadata = new MemoryStream();
        using var data = new MemoryStream();
        using var body = new BinaryWriter(metadata);
        using var resources = new BinaryWriter(data);
        new AudioAsset(clip, 3).Write(body, resources, Guid.Empty);
        Assert.Equal(96 + bytes + padding, data.Length);
        Assert.Equal(0, data.Length % 32);
        Assert.Equal(123, data.GetBuffer()[96 + bytes - 1]);
        Assert.True(data.GetBuffer().AsSpan(96 + bytes, padding).SequenceEqual(new byte[padding]));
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
