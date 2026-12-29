// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.AssetBundle;
using Xunit;

public class TypeTreeTests
{
    // Layout identifiers for self-authored prefabs and materials in a clean
    // Unity 6000.0.67f1 Win64 project without SDK or third-party assets.
    [Theory]
    [InlineData(1, "86e34eb8ee7642b089fb98c9d81dd9b0")]
    [InlineData(4, "55ef5908c66860587f939791f59650e6")]
    [InlineData(20, "04247aea38f678e8f811634396cb4039")]
    [InlineData(21, "c60098ac66a28b50aa0580db11bf018c")]
    [InlineData(23, "b47811b5366005e2b97826a07b238fa2")]
    [InlineData(28, "4646d2d1d56c2968fe29697e1cbff20c")]
    [InlineData(89, "591ce71b747408899cbe585bf74a7716")]
    [InlineData(33, "9d1630b1d7e3bc24abe46e5860a2a179")]
    [InlineData(43, "c18fd529f71dbfc0f9b3cdbfb98ea7cd")]
    [InlineData(48, "2ec7223dce3af4232b14ae1441bd7999")]
    [InlineData(54, "d20edf7c66b4636ba7f7f02f95f37402")]
    [InlineData(65, "52937a17846594e8f77820ba7dff15a9")]
    [InlineData(74, "b4377c9ecdec903d985ce3c669308faa")]
    [InlineData(82, "434b81a7219ad86ebe5fb71d4d235614")]
    [InlineData(83, "57a6370a001d5449abd37c2184ec5138")]
    [InlineData(84, "705e717fb1344cdc46329781f5d24b0f")]
    [InlineData(90, "06fc117ca6d965140ccc18ca840cc1a1")]
    [InlineData(91, "fc82e38aa4ec91a42bead3793b8ad3a8")]
    [InlineData(95, "a33b5c17a664fcb2f4bcdfa05c45774b")]
    [InlineData(108, "1a2798772aebe243ab21d13cdaa09ae3")]
    [InlineData(115, "1ef11aca485740f58970222ce928d7e9")]
    [InlineData(137, "7c67a729806278472108dc8d8e14315b")]
    [InlineData(142, "97da5f4688e45a57c8b42d4f42497297")]
    [InlineData(145, "6f4aef1e5a8d110a6f80e5098f2f2de7")]
    [InlineData(198, "f41c71fa9d23be63b609f55f255dc958")]
    [InlineData(199, "7bde3ad925eac38e461ffda4b6191c16")]
    [InlineData(319, "12d115929c27a86a7fa9ce97daefda18")]
    [InlineData(895512359, "c12b7f507c9e0dbf740e60a592332f64")]
    [InlineData(1183024399, "8e9fa24065bd2721260e553384642a1a")]
    [InlineData(1773428102, "95afc7f0784044d249d18f28800e7199")]
    [InlineData(1818360608, "317dd2603447429847a2572512402b11")]
    [InlineData(1818360609, "992367f0d4fbd4c191bd00062811f93d")]
    [InlineData(1818360610, "7a79cea36737a702ef33cff07e2afabd")]
    public void ComputesPlayerLayoutIdentifier(int classId, string expected)
    {
        Assert.Equal(expected, Convert.ToHexStringLower(TypeTree.Create(classId).TypeHash));
        Assert.Equal(expected, Convert.ToHexStringLower(TypeTree.Create(classId, commonStrings: true).TypeHash));
    }

    [Fact]
    public void AvatarTreeUsesSharedLabelsAndKeepsOtherFieldsLocal()
    {
        var tree = TypeTree.Create(1, commonStrings: true);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        tree.Write(writer);
        var bytes = stream.ToArray();
        // Two counts, then 32-byte nodes. The root type and name are both shared.
        Assert.Equal(0x80000000u | 172u, BitConverter.ToUInt32(bytes, 12)); // GameObject
        Assert.Equal(0x80000000u | 55u, BitConverter.ToUInt32(bytes, 16)); // Base
        Assert.Equal(0x80000000u | 981u, BitConverter.ToUInt32(bytes, 44)); // vector
        Assert.Equal(0u, BitConverter.ToUInt32(bytes, 48)); // m_Component
        var local = System.Text.Encoding.UTF8.GetString(bytes, 8 + tree.NodeCount * 32, BitConverter.ToInt32(bytes, 4));
        Assert.StartsWith("m_Component\0", local);
        Assert.DoesNotContain("GameObject\0", local);
        Assert.DoesNotContain("m_Name\0", local);
    }
}
