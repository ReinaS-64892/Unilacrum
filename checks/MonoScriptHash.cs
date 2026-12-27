#:property PublishAot=false
#:package HashLib4CSharp@1.5.0
// SPDX-License-Identifier: AGPL-3.0-or-later

// dotnet run --file checks/MonoScriptHash.cs
// Self-authored Unity 6000.0.67f1 fixtures. All inputs are declarations.
using System.Text;
using HashLib4CSharp.Base;
using HashLib4CSharp.Interfaces;

const string main = "Assembly-CSharp", tools = "Example.Tools";
const int align = 0x4000;
Node[] header = [
    new("MonoBehaviour", "Base", -1),
    new("PPtr<GameObject>", "m_GameObject", 12),
    new("int", "m_FileID", 4), new("SInt64", "m_PathID", 8),
    new("UInt8", "m_Enabled", 1, Meta: 0x4101),
    new("PPtr<MonoScript>", "m_Script", 12),
    new("int", "m_FileID", 4), new("SInt64", "m_PathID", 8),
    .. Text("m_Name")
];

static Node[] Text(string name) => [
    new("string", name, -1), new("Array", "Array", -1, 1, Meta: align),
    new("int", "size", 4), new("char", "data", 1)
];

int count = 0;
void Check(string name, string ns, string assembly, Node[] fields, string scriptId, string properties)
{
    var identity = Encoding.UTF8.GetBytes(name + ns + assembly);
    var hash = HashFactory.Crypto.CreateMD4();
    hash.Initialize();
    hash.TransformBytes(identity);
    // Finalize a copy. The layout follows the original name bytes without MD4 padding.
    var id = Convert.ToHexStringLower(hash.Clone().TransformFinal().GetBytes());
    using var bytes = new MemoryStream();
    using var writer = new BinaryWriter(bytes);
    foreach (var node in header.Concat(fields))
    {
        writer.Write(Encoding.UTF8.GetBytes(node.Type));
        writer.Write(Encoding.UTF8.GetBytes(node.Name));
        writer.Write(node.Size);
        writer.Write(node.TypeFlags);
        writer.Write(node.Version);
        writer.Write(node.Meta & align);
    }
    hash.TransformBytes(bytes.ToArray());
    var actual = Convert.ToHexStringLower(hash.TransformFinal().GetBytes());
    if (id != scriptId || actual != properties)
        throw new InvalidDataException($"{name} ({assembly}): {id} / {actual}, expected {scriptId} / {properties}");
    count++;
}

Node value = new("int", "value", 4), other = new("int", "other", 4), number = new("float", "value", 4);
const string alpha = "a2815ffa72ceff9fc734883b19438803", beta = "474ba3bab3ef6d76db169a6e5022ae38";
const string gamma = "1f43365c56f1af3b6daaf0920b93614c";
Check("Alpha", "Lab", main, [value], alpha, "e7823d5ed05046b96f5061d6c8f6c981");
Check("Alpha", "Lab", main, [other], alpha, "e405c60514e21a36135971520999f20f");
Check("Beta", "Lab", main, [value], beta, "79560811190a8f125da47ee7ca9b0c08");
Check("Beta", "Lab", main, [number], beta, "561700a0ccade8e9df359c9d01782dc5");
Check("Gamma", "Lab", main, [number], gamma, "329638f9890566aec721715ddb7b8189");
Check("Gamma", "Lab", main, [number, new("int", "n", 4)], gamma, "6eedd886de88f7579f038084debaafee");
Check("Delta", "Lab", main, [other], "4ae176dd1f8eb834aee66509d6dd0229", "30366fc49780d437407fb891da772f26");
Check("Delta", "Lab", "Custom", [other], "54c68bd3dcb2c514a392e018ab7eed9d", "abb32e0ffdae711f0e1738b2bdec2348");
Check("Alpha", "Alt", main, [other], "c55e28bb4a38cca674949d0faf2f44d9", "e93c9d38b921147a219e9259b60266b3");
Check("Omega", "Alt", main, [other], "92c993ecb0af2ea43423807e94c4502e", "47824a62229382fd05d75b14a5db4521");

Check("Bare", "", main, [], "36c97109008d7e380c242c2c9ef371e3", "ca19d5573429ca0557defd222d8c341c");
Check("表示", "実験.道具", "Experiment.Code", [new("int", "高さ", 4)],
    "f7cff04bab1488a8f3cbdd66cb72f022", "680c6f59b1f8fd30999025b98aa0c87d");
Check("PluginEntry", tools, "Experiment.Plugin", [value],
    "383d0fd69d5dd0903924e24f9c569362", "df37bd361be4ab552e1d5aeee005c0bf");
Check("PluginEntry", tools, "Experiment.Plugin.dll", [value],
    "feab6603f6f25b728f2d778cec3d1eb0", "87aff88f65b77df7e151191205e56f80");
const string conditional = "883bab88a3540a03a775ffdcb8f219a1";
Check("Conditional", tools, main, [value, new("int", "windows", 4)], conditional, "768ed977aa0b253036f511ecedc9e5b4");
Check("Conditional", tools, main, [value, new("float", "linux", 4)], conditional, "ac4bf60f839151834af2b275b7dd6a26");

Node index = new("int", "index", 4), octet = new("UInt8", "count", 1, Meta: align);
Node[] samples = [
    new("vector", "samples", -1), new("Array", "Array", -1, 1, Meta: align),
    new("int", "size", 4), new("int", "data", 4)
];
const string order = "79fad7aafd8e4486c9b0d298c05bf9df";
Check("OrderSample", tools, main, [index, octet, .. samples], order, "8aca0c5aa039c0cf4e7cfe9750ba86f3");
Check("OrderSample", tools, main, [index, .. samples, octet], order, "d4f4f25c67212d80772c96a4ad12bd35");
Check("TableAsset", tools, "Experiment.Code", [
    new("UInt8", "show", 1, Meta: 0x4100),
    new("Cell", "rows", -1), new("Array", "Array", -1, 1), new("int", "size", 4),
    new("Cell", "data", -1), new("int", "number", 4), .. Text("label"),
    new("Vector3f", "origin", 12), new("float", "x", 4), new("float", "y", 4), new("float", "z", 4),
    new("PPtr<$GameObject>", "target", 12), new("int", "m_FileID", 4), new("SInt64", "m_PathID", 8)
], "f670b2e77d702e3ecb179ccddfd6c102", "7cfe6aacd3497c23a3c1c864b734b455");
Check("ReferenceHost", tools, main, [
    new("managedReference", "record", 8, 2), new("SInt64", "rid", 8),
    new("ManagedReferencesRegistry", "references", -1, 4), new("int", "version", 4),
    new("vector", "RefIds", -1), new("Array", "Array", -1, 1, Meta: 0xc001), new("int", "size", 4),
    new("ReferencedObject", "data", -1), new("SInt64", "rid", 8),
    new("ReferencedManagedType", "type", -1), .. Text("class"), .. Text("ns"), .. Text("asm"),
    new("ReferencedObjectData", "data", 0)
], "0dd82f2f98e05a6c53ef0187ab19be92", "bca5eeae3f4422fb64ecc4b80d0190a2");
Console.WriteLine($"Matched {count} scriptID and m_PropertiesHash pairs.");

record struct Node(string Type, string Name, int Size, int TypeFlags = 0, int Version = 1, int Meta = 0);
