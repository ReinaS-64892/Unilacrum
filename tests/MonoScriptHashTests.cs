// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.AssetBundle;
using Xunit;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;

public class MonoScriptHashTests
{
    // Self-authored Unity 6000.0.67f1 declarations from MonoScriptHash.md.
    const string Main = "Assembly-CSharp", Tools = "Example.Tools";

    static void Check(string name, string ns, string assembly, Field[] fields, string id, string properties)
    {
        string file = assembly.EndsWith(".dll", StringComparison.Ordinal) ? assembly : assembly + ".dll";
        var script = new AvatarProfile.Script(file, ns, name);
        foreach (bool common in new[] { false, true })
        {
            var tree = TypeTree.CreateScript(script, assembly, fields, common);
            Assert.Equal(id, Convert.ToHexStringLower(tree.ScriptId));
            Assert.Equal(properties, Convert.ToHexStringLower(tree.TypeHash));
        }
    }

    // One self-authored MonoBehaviour built from an asmdef and as a precompiled
    // DLL. Both Windows and Linux produced the same bytes for each spelling.
    [Theory]
    [InlineData("Example.HashSample", "8a383543403450ea624af6f802116179", "9981c26eca5be4b52e606b2aa10bfbd2",
        "0f0f5eb430198e49a7daa2dcdb34dfe8f88fc9a45a78a05c51ee81b769437cb8")]
    [InlineData("Example.HashSample.dll", "9708afcbcc9a113a20c05c18f4310532", "2e6f4abd4de9a6b9265d544f8cb9c0b0",
        "7703814f289f8f9e7a7d4b391e8519f5254b83d1392cb6dd22836dae6862817c")]
    [InlineData(null, "9708afcbcc9a113a20c05c18f4310532", "2e6f4abd4de9a6b9265d544f8cb9c0b0",
        "7703814f289f8f9e7a7d4b391e8519f5254b83d1392cb6dd22836dae6862817c")]
    public void WritesMatchingMonoScriptRecordAndTypeTableHashes(string assembly, string id, string properties, string record)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var script = new AvatarProfile.Script("Example.HashSample.dll", "実験.Sample", "LocalSettings");
        var tree = PrefabBundleWriter.WriteMonoScript(writer, script, assembly, ComponentLayout.PipelineFields().ToArray());
        Assert.Equal(id, Convert.ToHexStringLower(tree.ScriptId));
        Assert.Equal(properties, Convert.ToHexStringLower(tree.TypeHash));
        Assert.Equal(record, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream.ToArray())));
    }

    [Fact]
    public void IdentityAndLayoutContributeToOneHash()
    {
        Field value = new("int", "value", 4), other = new("int", "other", 4), number = new("float", "value", 4);
        const string alpha = "a2815ffa72ceff9fc734883b19438803", beta = "474ba3bab3ef6d76db169a6e5022ae38";
        const string gamma = "1f43365c56f1af3b6daaf0920b93614c";
        Check("Alpha", "Lab", Main, [value], alpha, "e7823d5ed05046b96f5061d6c8f6c981");
        Check("Alpha", "Lab", Main, [other], alpha, "e405c60514e21a36135971520999f20f");
        Check("Beta", "Lab", Main, [value], beta, "79560811190a8f125da47ee7ca9b0c08");
        Check("Beta", "Lab", Main, [number], beta, "561700a0ccade8e9df359c9d01782dc5");
        Check("Gamma", "Lab", Main, [number], gamma, "329638f9890566aec721715ddb7b8189");
        Check("Gamma", "Lab", Main, [number, new("int", "n", 4)], gamma, "6eedd886de88f7579f038084debaafee");
        Check("Delta", "Lab", Main, [other], "4ae176dd1f8eb834aee66509d6dd0229", "30366fc49780d437407fb891da772f26");
        Check("Delta", "Lab", "Custom", [other], "54c68bd3dcb2c514a392e018ab7eed9d", "abb32e0ffdae711f0e1738b2bdec2348");
        Check("Alpha", "Alt", Main, [other], "c55e28bb4a38cca674949d0faf2f44d9", "e93c9d38b921147a219e9259b60266b3");
        Check("Omega", "Alt", Main, [other], "92c993ecb0af2ea43423807e94c4502e", "47824a62229382fd05d75b14a5db4521");
    }

    [Fact]
    public void UsesExactUtf8NamesAndSerializedAssemblySpelling()
    {
        Check("Bare", "", Main, [], "36c97109008d7e380c242c2c9ef371e3", "ca19d5573429ca0557defd222d8c341c");
        Check("表示", "実験.道具", "Experiment.Code", [new("int", "高さ", 4)],
            "f7cff04bab1488a8f3cbdd66cb72f022", "680c6f59b1f8fd30999025b98aa0c87d");
        Check("PluginEntry", Tools, "Experiment.Plugin", [new("int", "value", 4)],
            "383d0fd69d5dd0903924e24f9c569362", "df37bd361be4ab552e1d5aeee005c0bf");
        Check("PluginEntry", Tools, "Experiment.Plugin.dll", [new("int", "value", 4)],
            "feab6603f6f25b728f2d778cec3d1eb0", "87aff88f65b77df7e151191205e56f80");
    }

    [Fact]
    public void UsesPlayerFieldsInDeclarationOrderAndOnlyTheAlignmentBit()
    {
        const string conditional = "883bab88a3540a03a775ffdcb8f219a1";
        Field value = new("int", "value", 4);
        Check("Conditional", Tools, Main, [value, new("int", "windows", 4)], conditional, "768ed977aa0b253036f511ecedc9e5b4");
        Check("Conditional", Tools, Main, [value.WithFlags(1), new("float", "linux", 4)], conditional, "ac4bf60f839151834af2b275b7dd6a26");

        const string order = "79fad7aafd8e4486c9b0d298c05bf9df";
        Field index = new("int", "index", 4), octet = new("UInt8", "count", 1, TypeTree.Align);
        Field samples = new("vector", "samples", -1, TypeTree.Variable, element: new("int", "data", 4));
        Check("OrderSample", Tools, Main, [index, octet, samples], order, "8aca0c5aa039c0cf4e7cfe9750ba86f3");
        Check("OrderSample", Tools, Main, [index, samples, octet], order, "d4f4f25c67212d80772c96a4ad12bd35");
    }

    [Fact]
    public void IncludesNestedListStringAndPointerNodes()
    {
        Check("TableAsset", Tools, "Experiment.Code", [
            new("UInt8", "show", 1, 0x4100),
            new("Cell", "rows", -1, element: new("Cell", "data", -1, members: [
                new("int", "number", 4), new("string", "label", -1)])),
            new("Vector3f", "origin", 12, members: [new("float", "x", 4), new("float", "y", 4), new("float", "z", 4)]),
            new("PPtr<$GameObject>", "target", 12)
        ], "f670b2e77d702e3ecb179ccddfd6c102", "7cfe6aacd3497c23a3c1c864b734b455");
    }

    [Fact]
    public void IncludesManagedReferenceTypeFlagsInTheHostDeclaration()
    {
        // Layout only. The writer does not serialize managed reference graphs.
        Field rid = new("SInt64", "rid", 8);
        Field type = new("ReferencedManagedType", "type", -1, members: [
            new("string", "class", -1), new("string", "ns", -1), new("string", "asm", -1)]);
        Field item = new("ReferencedObject", "data", -1, members: [rid, type, new("ReferencedObjectData", "data", 0)]);
        Check("ReferenceHost", Tools, Main, [
            new("managedReference", "record", 8, members: [rid]),
            new("ManagedReferencesRegistry", "references", -1, members: [
                new("int", "version", 4), new("vector", "RefIds", -1, element: item, arrayFlags: 0xc001)])
        ], "0dd82f2f98e05a6c53ef0187ab19be92", "bca5eeae3f4422fb64ecc4b80d0190a2");
    }
}
