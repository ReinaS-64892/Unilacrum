// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Yaml;

namespace Unilacrum.ProjectTest;

// Additional semantic test, independent of the complete project archive.
internal static class SceneChecks
{
    public static void Run(string source, string local, Report report)
    {
        var directory = Directory.CreateDirectory(Path.Combine(local, "scenes")).FullName;
        var index = UnityProject.Scan(source);
        foreach (var asset in index.Assets)
        {
            string ext = Path.GetExtension(asset.Path).ToLowerInvariant();
            if (ext is not (".unity" or ".prefab")) continue;
            string path = asset.Path;
            var stage = "scene-import";
            var verified = new HashSet<long>();
            SceneImport? sourceModel = null;
            string outcome = "ImportError";
            try
            {
                if (asset.Content == null) throw new InvalidDataException();
                sourceModel = SceneYaml.Import(asset.Content, index, allowLoss: true);
                outcome = sourceModel.Omissions.Count == 0 ? "Imported" : "WithOmissions";

                stage = "scene-package";
                string package = Path.Combine(directory, report.Id(path) + ".ulac");
                using (var dest = File.Open(package, FileMode.CreateNew, FileAccess.Write))
                    ScenePackage.Write(dest, sourceModel.Document);
                using var stream = File.OpenRead(package);
                var decoded = ScenePackage.Read(stream);
                stage = "scene-export";
                var exported = SceneYaml.Export(decoded, "Test" + ext);
                var restored = SceneYaml.Import(exported[0].Content!, new ReferenceIndex(exported), allowLoss: true);
                stage = "scene-compare";
                Compare(asset, index, sourceModel, restored.Document, report, verified);
                report.Scenes++;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (sourceModel == null && error is InvalidDataException &&
                    asset.Content?.Documents.FirstOrDefault(d => d.Stripped || d.ClassId == 1001) is { } prefab)
                {
                    outcome = "InvalidWithPrefab";
                    report.Issue(stage, outcome, path, "PrefabInstance を含むファイルの構造検査に失敗", true,
                        before: prefab.Root.Line, classId: prefab.ClassId);
                }
                else if (sourceModel == null && asset.Content?.Documents.Any(d => d.ClassId == 224) == true &&
                         error is InvalidDataException)
                {
                    outcome = "InvalidWithRectTransform";
                    report.Issue(stage, outcome, path, "RectTransform を含む階層で構造検査に失敗", true);
                }
                else report.Error(stage, path, error);
            }
            finally
            {
                report.Components.Record(asset, sourceModel, outcome, report, verified);
            }
        }
    }

    static void Compare(UnityAsset asset, ReferenceIndex index, SceneImport imported, SceneDocument copy,
        Report report, HashSet<long> verified)
    {
        var path = asset.Path;
        var input = asset.Content!;
        var original = imported.Document;
        var a = original.Validate();
        var b = copy.Validate();
        if (a.Count != b.Count)
        {
            report.Issue("scene-compare", "ObjectCount", path, "GameObject 数の違い");
            return;
        }
        var settings = input.Documents.Where(d => !d.Stripped && d.ClassId is 29 or 104 or 157 or 196).ToList();
        if (settings.Count != copy.Settings.Count)
            report.Issue("scene-compare", "SettingCount", path, "シーン設定の文書数が異なる");
        for (int i = 0; i < Math.Min(settings.Count, copy.Settings.Count); i++)
        {
            var setting = copy.Settings[i];
            if (!YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(settings[i]), setting.ToDocument()))
                report.Issue("scene-compare", "SettingData", path, "シーン設定の順序・値または参照が異なる",
                    classId: settings[i].ClassId);
            else Increment(report.VerifiedSettings, setting.Kind.ToString());
        }
        var documents = input.Documents.ToDictionary(d => d.FileId!.Value);
        var instances = copy.PrefabInstances.ToDictionary(p => p.FileId);
        foreach (var source in original.PrefabInstances)
        {
            if (!instances.Remove(source.FileId, out var restored) ||
                source.HierarchyLink != restored.HierarchyLink || source.SiblingIndex != restored.SiblingIndex)
            {
                report.Issue("scene-compare", "PrefabLink", path, "Prefab の参照または兄弟順が異なる");
                continue;
            }
            var expected = source.Stripped.Select(d => d.FileId)
                .Concat(source.ComponentDocuments.Select(c => c.FileId)).Append(source.FileId).ToHashSet();
            bool match = true;
            foreach (var doc in restored.Stripped.Concat(restored.ComponentDocuments.Select(c => c.ToDocument()))
                         .Append(restored.ToDocument()))
            {
                if (!expected.Remove(doc.FileId) ||
                    !YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(documents[doc.FileId]), doc))
                {
                    match = false;
                    continue;
                }
                if (doc.Stripped) report.VerifiedStripped++;
                else if (doc.ClassId != 1001) verified.Add(doc.FileId);
            }
            if (!match || expected.Count != 0)
                report.Issue("scene-compare", "PrefabData", path, "Prefab の変更・追加文書・stripped 文書が異なる");
            else
            {
                report.VerifiedPrefabInstances++;
                report.VerifiedOverrides += source.Overrides.Count();
            }
        }
        if (instances.Count != 0)
            report.Issue("scene-compare", "PrefabCount", path, "復元側で Prefab が増加");
        var before = new Dictionary<string, int>();
        var after = new Dictionary<string, int>();
        var meshA = new Dictionary<string, int>();
        var meshB = new Dictionary<string, int>();
        var matA = new Dictionary<string, int>();
        var matB = new Dictionary<string, int>();
        var leftMeshes = original.Meshes;
        var rightMeshes = copy.Meshes;
        var leftColors = original.Materials;
        var rightColors = copy.Materials;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            before.Add(x.Id, i);
            after.Add(y.Id, i);
            void Diff(string code, string reason) =>
                report.Issue("scene-compare", code, path, reason, position: $"node[{i}]");
            if (x.Name != y.Name || x.PrefabParentFileId != y.PrefabParentFileId || (x.ParentId == null ? -1 : before[x.ParentId]) !=
                (y.ParentId == null ? -1 : after[y.ParentId]))
                Diff("Hierarchy", "名前・親子関係・兄弟順の違い");
            void Attribute(string key, bool matches, bool nonDefault, string reason)
            {
                if (!matches) Diff(key, reason);
                else if (nonDefault && x.Id == y.Id) report.VerifiedNonDefaultAttributes[key]++;
            }
            Attribute("Active", x.Active == y.Active, !x.Active, "有効状態の違い");
            Attribute("Tag", x.Tag == y.Tag, x.Tag != "Untagged", "タグの違い");
            Attribute("Layer", x.Layer == y.Layer, x.Layer != 0, "レイヤーの違い");
            Attribute("StaticFlags", x.StaticFlags == y.StaticFlags, x.StaticFlags != 0, "静的フラグの違い");
            if (x.LocalPosition != y.LocalPosition || x.LocalScale != y.LocalScale ||
                (x.LocalRotation != y.LocalRotation && x.LocalRotation != -y.LocalRotation))
                Diff("Transform", "ローカル位置・回転・スケールの違い");
            if (x.Id != y.Id || !x.SourceComponentOrder.SequenceEqual(y.SourceComponentOrder) ||
                x.Components.Count != y.Components.Count)
                Diff("ComponentOrder", "所有者・コンポーネントの数または順序が異なる");
            else
            {
                for (int j = 0; j < x.Components.Count; j++)
                {
                    var component = x.Components[j];
                    var raw = YamlProtobuf.ToDocument(documents[component.FileId]);
                    if (YamlProtobuf.SameStructure(raw, y.Components[j].ToDocument()))
                        verified.Add(component.FileId);
                    else report.Issue("scene-compare", "ComponentData", path,
                        "コンポーネントの識別子・フィールドまたは参照が異なる",
                        position: $"node[{i}].component[{j}]", classId: component.ClassId);
                }
            }
            if (imported.LinkedRenderers.TryGetValue(x.Id, out var reason))
            {
                var link = x.LinkedRendering!;
                if (y.LinkedRendering == null ||
                    (link.Filter != null && !verified.Contains(link.Filter.FileId)) ||
                    (link.Renderer != null && !verified.Contains(link.Renderer.FileId)))
                    continue; // Already counted by ComponentOrder or ComponentData.
                report.VerifiedLinkedRenderers++;
                Increment(report.RenderingLinkReasons, reason.ToString());
                if (link.Mesh is { } mesh)
                    Increment(report.RenderingReferenceStatus, "Mesh" + index.Resolve(asset, mesh).Status);
                foreach (var material in link.Materials)
                    Increment(report.RenderingReferenceStatus, "Material" + index.Resolve(asset, material).Status);
            }
            if (x.MeshId.Length == 0 || y.MeshId.Length == 0)
            {
                if (x.MeshId != y.MeshId) Diff("Renderer", "描画要素の有無が異なる");
                continue;
            }
            meshA.TryAdd(x.MeshId, i);
            meshB.TryAdd(y.MeshId, i);
            matA.TryAdd(x.MaterialId, i);
            matB.TryAdd(y.MaterialId, i);
            if (meshA[x.MeshId] != meshB[y.MeshId] || matA[x.MaterialId] != matB[y.MaterialId])
                Diff("Sharing", "リソースの共有関係が異なる");
            if (matA[x.MaterialId] == i && leftColors[x.MaterialId].BaseColor != rightColors[y.MaterialId].BaseColor)
                Diff("Color", "マテリアルの色が異なる");
            if (meshA[x.MeshId] == i &&
                (!leftMeshes[x.MeshId].Vertices.SequenceEqual(rightMeshes[y.MeshId].Vertices) ||
                 !leftMeshes[x.MeshId].Triangles.SequenceEqual(rightMeshes[y.MeshId].Triangles)))
                Diff("Geometry", "頂点またはインデックスの違い");
        }
    }

    static void Increment(Dictionary<string, int> counts, string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
}
