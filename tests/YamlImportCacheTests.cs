// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;

public sealed partial class AvatarPrefabTests
{
    [Fact]
    public void RectTransformHierarchyIsOnlyAvailableToDiscovery()
    {
        var scene = new SceneDocument();
        scene.CreateGameObject("Root").CreateChild("Panel");
        var text = Unilacrum.Yaml.SceneYaml.Export(scene, "demo.prefab").First().Content.Source
            .Replace("--- !u!4 &", "--- !u!224 &").Replace("Transform:", "RectTransform:");
        var cache = new YamlAssetCache();
        MemoryStream Read() => new(Encoding.UTF8.GetBytes(text));
        var root = Assert.Single(cache.ReadScene(Read(), hierarchyOnly: true).Roots);
        Assert.Equal("Panel", Assert.Single(root.Children).Name);
        Assert.Throws<NotSupportedException>(() => cache.ReadScene(Read()));
        Assert.Throws<NotSupportedException>(() => cache.ReadScene(Read(), _ => { }));
    }

    [Fact]
    public void UnattachedPreviewDocumentsNeverPopulateStrictCache()
    {
        var scene = new SceneDocument();
        scene.CreateGameObject("Root");
        var text = Unilacrum.Yaml.SceneYaml.Export(scene, "demo.prefab").First().Content.Source +
            "\n--- !u!43 &4300000\nMesh:\n  m_Name: Orphan\n";
        var cache = new YamlAssetCache();
        MemoryStream Read() => new(Encoding.UTF8.GetBytes(text));
        var warnings = new List<string>();
        Assert.Single(cache.ReadScene(Read(), warnings.Add).Nodes);
        Assert.Contains("Unattached document", Assert.Single(warnings));
        Assert.Throws<NotSupportedException>(() => cache.ReadScene(Read()));
    }

    [Fact]
    public void ReusedClipRebindsPathAndLoopingAndInvalidatesOnEdit()
    {
        const string yaml = """
            --- !u!74 &7400000
            AnimationClip:
              m_Name: Held
              m_SampleRate: 30
              m_WrapMode: 0
              m_Bounds:
                m_Center: {x: 0, y: 0, z: 0}
                m_Extent: {x: 1, y: 1, z: 1}
              m_AnimationClipSettings:
                m_StartTime: 0
                m_StopTime: 1
                m_LoopTime: 1
              m_FloatCurves:
              - classID: 137
                attribute: blendShape.Smile
                path: Face
                curve:
                  m_Curve:
                  - {time: 0, value: 10}
            """;
        Dependency("One.anim", ClipGuid, yaml);
        string prefab = ControllerFixture($"{{fileID: 7400000, guid: {ClipGuid}, type: 2}}");
        ObjectSnapshot Clip(bool loop)
        {
            var snapshots = Project(prefab).Roots.Single().Snapshots.Values;
            var clip = Assert.Single(snapshots, s => s.TypeName == "AnimationClip");
            var controller = Assert.Single(snapshots, s => s.TypeName == "AnimatorController");
            Assert.All(controller["clips"].Children, field => Assert.Equal(clip.Key, field.Value));
            Assert.All(controller["layers"].Children.Single()["states"].Children,
                state => Assert.Equal(loop, state["loop"].Value));
            return clip;
        }
        Assert.Equal("Assets/One.anim", Clip(true)["assetPath"].Value);
        foreach (string suffix in new[] { "", ".meta" })
            File.Move(Path.Combine(assets, "One.anim" + suffix), Path.Combine(assets, "Two.anim" + suffix));
        Assert.Equal("Assets/Two.anim", Clip(true)["assetPath"].Value);
        File.WriteAllText(Path.Combine(assets, "Two.anim"), yaml.Replace("m_LoopTime: 1", "m_LoopTime: 0"));
        Assert.Equal(false, Clip(false)["loop"].Value);

        // Two sibling state motions now point to different files. Preserve
        // traversal order and assign distinct keys even for identical bytes.
        const string second = "ff63dd010d411f66c23ef19368829f15";
        Dependency("Three.anim", second, File.ReadAllText(Path.Combine(assets, "Two.anim")));
        string path = Path.Combine(assets, "Test.controller");
        string controller = File.ReadAllText(path);
        int index = controller.LastIndexOf(ClipGuid, StringComparison.Ordinal);
        File.WriteAllText(path, controller[..index] + second + controller[(index + ClipGuid.Length)..]);
        var parallel = Project(prefab).Roots.Single().Snapshots;
        var table = parallel.Values.Single(s => s.TypeName == "AnimatorController")["clips"].Children;
        Assert.Equal(new[] { "Assets/Two.anim", "Assets/Three.anim" },
            table.Select(field => parallel[field.GetValue<string>()]["assetPath"].GetValue<string>()));

    }

    [Fact]
    public void CachedYamlIsPrivateToEachConsumer()
    {
        const string text = "--- !u!114 &17\nMonoBehaviour:\n  m_Name: Original\n";
        var cache = new YamlAssetCache();
        var bytes = Encoding.UTF8.GetBytes(text);
        var file = cache.ReadDocuments(new MemoryStream(bytes));
        file.Documents.Single().Nodes.Clear();
        Parallel.For(0, 6, i =>
        {
            var copy = cache.ReadDocuments(new MemoryStream(bytes));
            Assert.Equal("Original", ComponentValue.FromDocument(copy.Documents.Single())["MonoBehaviour"]["m_Name"].Scalar);
            copy.Documents.Clear();
        });
        Assert.Throws<InvalidDataException>(() =>
            cache.ReadDocuments(new MemoryStream(Encoding.UTF8.GetBytes("--- !u!114 &0\nBad: {}"))));
    }
}
