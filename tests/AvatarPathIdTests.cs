// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class AvatarPathIdTests
{
    const string Prefab = "2670d20d0c70d187084f90df8836f14f";
    const long Local = 21917907106163877L;
    const long GameObjectId = -4630693564921976509L;

    [Theory]
    // Self-authored Unity 6000.0.67f1 TextAsset, prefab and Mesh fixtures.
    [InlineData("59911b12564c6f42cb29c67c1f2a24a7", 3, 4900000L, 6712758908124172395L)]
    [InlineData(Prefab, 3, Local, GameObjectId)]
    [InlineData(Prefab, 3, 2040673877538565076L, -7107557016933457604L)]
    [InlineData("0bab7f190b06b86fea69de87f32aaf9a", 2, 4300000L, 6497352869412110454L)]
    // Synthetic signed inputs, checked with an independent implementation.
    [InlineData("00112233445566778899aabbccddeeff", 3, -5432100L, 1804468957566145782L)]
    [InlineData("00112233445566778899aabbccddeeff", 3, long.MinValue, -6536472949792066092L)]
    [InlineData("00112233445566778899aabbccddeeff", 3, long.MaxValue, -9020749396527833862L)]
    public void UsesLowercaseAsciiAndLittleEndianIntegers(string guid, int fileType, long local, long expected) =>
        Assert.Equal(expected, AvatarPathIds.Calculate(guid, fileType, local));

    [Theory]
    [InlineData("")]
    [InlineData("2670d20d-0c70-d187-084f-90df8836f14f")]
    [InlineData("2670D20D0C70D187084F90DF8836F14F")]
    [InlineData("2670d20d0c70d187084f90df8836f14x")]
    public void RejectsNonCanonicalIdentifiers(string guid) =>
        Assert.Throws<InvalidDataException>(() => AvatarPathIds.Calculate(guid, 3, Local));

    static F Entry(string key, long local) => F.Group("data", "ObjectIdentifier", [
        F.Scalar("key", "string", key), F.Scalar("guid", "string", Prefab),
        F.Scalar("fileType", "int", 3), F.Scalar("local", "long", local)
    ]);

    static ObjectSnapshot Packing(params F[] rows) => new("AvatarPacking", "BuildReport", [
        F.Group("objects", "vector", rows, "ObjectIdentifier"),
        F.Group("packed", "vector", new long[] { 1, GameObjectId, 2345 }.Select(n => F.Scalar("data", "long", n)), "long")
    ]);

    [Fact]
    public void UsesOnlyCalculatedIdsConfirmedByThisReport()
    {
        var ids = AvatarPathIds.Confirmed(Packing(Entry("match", Local), Entry("unrelated", Local + 1)));
        Assert.Equal(GameObjectId, Assert.Single(ids).Value);
        Assert.True(ids.ContainsKey("match"));
        Assert.Throws<InvalidDataException>(() =>
            AvatarPathIds.Confirmed(Packing(Entry("duplicate", Local), Entry("duplicate", Local))));
    }

    [Fact]
    public void MixedPreloadsAndReferencesUseTheSameMappingAndLeaveExternalIdsAlone()
    {
        using var stream = new MemoryStream();
        using var writer = new PrefabBundleWriter.RecordWriter(stream, true, new Dictionary<long, long> { [3] = GameObjectId });
        writer.WriteLocalPreloads(2, 2);
        PrefabBundleWriter.Reference(writer, 3);
        PrefabBundleWriter.Reference(writer, new PlayerReference(3, 1));
        using var expected = new MemoryStream();
        using var bytes = new BinaryWriter(expected);
        bytes.Write(0);
        bytes.Write(GameObjectId);
        bytes.Write(0);
        bytes.Write(-2606959012126976886L);
        bytes.Write(0);
        bytes.Write(GameObjectId);
        bytes.Write(1);
        bytes.Write(3L);
        Assert.Equal(expected.ToArray(), stream.ToArray());
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(-2606959012126976886L)] // fallback assigned to internal path 2
    public void RejectsReservedOrCollidingPathIdsBeforeWritingPreloads(long invalid)
    {
        using var stream = new MemoryStream();
        using var writer = new PrefabBundleWriter.RecordWriter(stream, true, new Dictionary<long, long> { [3] = invalid });
        Assert.Throws<InvalidDataException>(() => writer.WriteLocalPreloads(2, 2));
        Assert.Equal(0, stream.Length);
    }
}
