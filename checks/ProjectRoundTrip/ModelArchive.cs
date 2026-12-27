// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Google.Protobuf;
using Unilacrum.ProjectTest.Wire;
using Unilacrum.Yaml;
using Unilacrum.Yaml.Wire;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

namespace Unilacrum.ProjectTest;

internal static class ModelArchive
{
    const int Roots = 1660057539;

    public static SceneArchive Encode(UnityYamlFile file, Report report)
    {
        // Keep external resources as links to their own project entries.
        // RectTransform shares the hierarchy/TRS projection. Its anchors, pivot
        // and other UI fields stay in the ordered extension data.
        var projection = file;
        if (file.Documents.Any(d => d.ClassId == 224 && !d.Stripped))
        {
            var tree = YamlProtobuf.ToMessage(file, includeSource: false);
            foreach (var d in tree.Documents.Where(d => d.ClassId == 224 && !d.Stripped))
            {
                var key = ComponentValue.FromDocument(d).Entries.Single().Key;
                if (key.Scalar != "RectTransform") throw new InvalidDataException();
                d.ClassId = 4;
                key.Scalar = "Transform";
            }
            projection = YamlProtobuf.FromMessage(tree);
        }
        var imported = SceneYaml.Import(projection, resources: null, allowLoss: true);
        var detached = imported.Omissions.Select(o => o.Kind == OmissionKind.Unattached
            ? o.Document.FileId!.Value : throw new InvalidDataException()).ToHashSet();
        using var buffer = new MemoryStream();
        ScenePackage.Write(buffer, imported.Document);
        var archive = new SceneArchive { ScenePackage = ByteString.CopyFrom(buffer.GetBuffer(), 0, (int)buffer.Length) };
        foreach (var doc in file.Documents)
        {
            var id = doc.FileId!.Value;
            if (detached.Contains(id)) archive.Layout.Add(YamlProtobuf.ToDocument(doc));
            else if (!doc.Stripped && doc.ClassId is 1 or 4 or 224 or Roots)
            {
                var layout = YamlProtobuf.ToDocument(doc);
                Transfer(layout, null);
                archive.Layout.Add(layout);
            }
            else archive.Layout.Add(new Document { FileId = id, ClassId = doc.ClassId!.Value, Stripped = doc.Stripped });
        }
        report.SceneModels++;
        report.SceneDocuments += archive.Layout.Count - detached.Count;
        report.GenericDocuments += detached.Count;
        report.DetachedDocuments += detached.Count;
        return archive;
    }

    public static void Decode(Stream input, Stream output, string extension)
    {
        var archive = SceneArchive.Parser.ParseFrom(input);
        using var buffer = new MemoryStream(archive.ScenePackage.ToByteArray(), writable: false);
        var scene = ScenePackage.Read(buffer);
        var assets = SceneYaml.Export(scene, "Restored" + extension);
        var docs = assets.Single().Content!.Documents;
        var generated = docs.Where(d => d.ClassId != Roots).ToDictionary(d => d.FileId!.Value);
        var roots = docs.SingleOrDefault(d => d.ClassId == Roots);
        var result = new YamlFile { Major = 1 };
        foreach (var layout in archive.Layout)
        {
            UnityDocument? doc;
            if (layout.ClassId == Roots) { doc = roots; roots = null; }
            else generated.Remove(layout.FileId, out doc);
            if (doc == null)
            {
                if (layout.Nodes.Count == 0 || layout.ClassId is 1 or 4 or 224 or Roots)
                    throw new InvalidDataException("Missing projected document.");
                result.Documents.Add(layout);
                continue;
            }
            int projectedClass = layout.ClassId == 224 && !layout.Stripped ? 4 : layout.ClassId;
            if (doc.ClassId != projectedClass || doc.Stripped != layout.Stripped)
                throw new InvalidDataException("Projected document changed identity.");
            var rebuilt = YamlProtobuf.ToDocument(doc);
            if (layout.Nodes.Count == 0) result.Documents.Add(rebuilt);
            else
            {
                Transfer(layout, rebuilt);
                result.Documents.Add(layout);
            }
        }
        // Older scenes have no SceneRoots document. Don't invent one on restore.
        if (generated.Count != 0) throw new InvalidDataException("Unexpected projected document.");
        using var writer = new StreamWriter(output, new System.Text.UTF8Encoding(false), leaveOpen: true);
        writer.Write(YamlProtobuf.FromMessage(result).Source);
    }

    // Remove semantic scalars on encode and supply them exclusively from the
    // decoded model on restore. Preserve unknown keys, tags, order and optionality.
    static void Transfer(Document layout, Document? generated)
    {
        static ComponentValue Body(Document d) => ComponentValue.FromDocument(d).Entries.Single().Value;
        var body = Body(layout);
        var source = generated == null ? null : Body(generated);
        foreach (var (key, value) in body.Entries)
        {
            if (key.Kind != Kind.Scalar) continue;
            string name = key.Scalar;
            switch (layout.ClassId == 224 ? 4 : layout.ClassId, name)
            {
                case (1, "m_Name" or "m_TagString" or "m_IsActive" or "m_Layer"):
                    value.Scalar = source?[name].Scalar ?? "";
                    break;
                case (1, "m_StaticEditorFlags"):
                    if (source == null) value.Scalar = value.Scalar.StartsWith('-') ? "-" : "";
                    else
                    {
                        var flags = uint.Parse(source[name].Scalar, CultureInfo.InvariantCulture);
                        value.Scalar = value.Scalar == "-" ? unchecked((int)flags).ToString(CultureInfo.InvariantCulture)
                            : source[name].Scalar;
                    }
                    break;
                case (4, "m_LocalPosition" or "m_LocalRotation" or "m_LocalScale"):
                    foreach (string axis in name == "m_LocalRotation" ? Axes4 : Axes3)
                    {
                        var channel = value[axis];
                        // Retain only noncanonical spellings. A changed projection must
                        // never be hidden by a preserved spelling of the old float.
                        if (source == null)
                        {
                            if (Float(channel.Scalar).ToString("R", CultureInfo.InvariantCulture) == channel.Scalar)
                                channel.Scalar = "";
                        }
                        else if (channel.Scalar == "" || Float(channel.Scalar) != Float(source[name][axis].Scalar))
                            channel.Scalar = source[name][axis].Scalar;
                    }
                    break;
                case (4, "m_GameObject" or "m_Father"):
                    value["fileID"].Scalar = source?[name]["fileID"].Scalar ?? "";
                    break;
                case (1, "m_Component"):
                case (4, "m_Children"):
                case (Roots, "m_Roots"):
                    var items = source?[name].Items.ToArray();
                    int i = 0;
                    foreach (var item in value.Items)
                    {
                        var pointer = name == "m_Component" ? item.Entries.Single().Value : item;
                        pointer["fileID"].Scalar = items == null ? "" :
                            (name == "m_Component" ? items[i]["component"] : items[i])["fileID"].Scalar;
                        i++;
                    }
                    if (items != null && items.Length != i) throw new InvalidDataException("Changed reference count.");
                    break;
            }
        }
    }

    static readonly string[] Axes3 = ["x", "y", "z"];
    static readonly string[] Axes4 = ["x", "y", "z", "w"];
    static float Float(string text) => float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
