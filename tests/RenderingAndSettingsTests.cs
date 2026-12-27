// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using Unilacrum;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;
using Xunit;

public class RenderingAndSettingsTests
{
    private static SceneDocument Package(SceneDocument scene, byte minor = 5)
    {
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, minor }, prefix);
        }
        stream.Position = 0;
        return ScenePackage.Read(stream);
    }

    [Fact]
    public void HumanoidPreservesExplicitMappingAndReferencePose()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("rig", "Rig");
        scene.AddNode("pelvis", "Pelvis", "rig");
        var zero = System.Numerics.Vector3.Zero;
        var one = System.Numerics.Vector3.One;
        var rotation = System.Numerics.Quaternion.Identity;
        var bone = new SceneHumanBone("Pelvis", "Hips", false, -one, one, one * .1f, .4f);
        var root = new SceneSkeletonBone("Rig", zero, rotation, one);
        var hips = new SceneSkeletonBone("Pelvis", one, rotation, one, "Rig");
        node.HumanoidAvatar = new SceneHumanoidAvatar("Avatar", [bone], [root, hips],
            armTwist: .25f, feetSpacing: .15f, translationDoF: true, cullUpdateTransforms: true);
        var copy = Package(scene, 24);
        var rig = Assert.IsType<SceneHumanoidAvatar>(copy.Nodes.Single(n => n.Id == "rig").HumanoidAvatar);
        var mapping = Assert.Single(rig.Human);
        Assert.Equal("Hips", mapping.HumanName);
        Assert.Equal("Pelvis", mapping.BoneName);
        Assert.False(mapping.UseDefaultValues);
        Assert.Equal(-one, mapping.Min);
        Assert.Equal(one, mapping.Max);
        Assert.Equal(one * .1f, mapping.Center);
        Assert.Equal(.4f, mapping.AxisLength);
        Assert.Equal("Rig", rig.Skeleton[1].ParentName);
        Assert.Equal(one, rig.Skeleton[1].Position);
        Assert.Equal(.25f, rig.ArmTwist);
        Assert.Equal(.15f, rig.FeetSpacing);
        Assert.True(rig.TranslationDoF);
        Assert.True(rig.CullUpdateTransforms);
        Assert.Throws<NotSupportedException>(() => SceneYaml.Export(copy, "Rig.prefab"));
        Assert.Throws<NotSupportedException>(() => new Unilacrum.AssetBundle.PrefabPlan(copy,
            Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64));
        Assert.Throws<InvalidDataException>(() => new SceneSkeletonBone("Hips", zero, default, one));
        Assert.Throws<InvalidDataException>(() => new SceneHumanoidAvatar("A", [bone, bone], [root, hips]));
        Assert.Throws<InvalidDataException>(() => new SceneHumanoidAvatar("A", [bone], [root, hips], feetSpacing: float.NaN));
        node.GenericAvatar = new SceneGenericAvatar("Other");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void HumanoidModelSettingsAndPoseSurviveCloningAndPackaging()
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("root", "Model");
        var hips = scene.AddNode("hips", "Hips", root.Id);
        hips.LocalPosition = System.Numerics.Vector3.UnitY;
        var description = new SceneHumanDescription([new SceneHumanBone("Hips", "Hips")],
            scene.Nodes.Select(n => new SceneSkeletonBone(n.Name, n.LocalPosition, n.LocalRotation, n.LocalScale)));
        var rig = description.CreateAvatar("Input", false, true, 1.5f, true).WithModelPose(scene);
        root.HumanoidAvatar = rig.CreateAvatar("Output");
        var saved = Package(scene, 72).Roots.Single().HumanoidAvatar;
        Assert.Equal("Output", saved.Name);
        Assert.True(saved.HasExtraRoot);
        Assert.True(saved.SkeletonHasParents);
        Assert.Equal(1.5f, saved.GlobalScale);
        Assert.Equal(hips.LocalPosition, saved.DefaultPose[1].Position);
    }

    [Fact]
    public void HumanoidSourceMayHaveAnIndependentDescriptionWithoutCreatingAnAvatar()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("copy", "Target");
        const string guid = "1234567890abcdef1234567890abcdef";
        Assert.Throws<InvalidDataException>(() => node.SetHumanoidAvatarSource(guid, 0));
        Assert.Throws<InvalidDataException>(() => node.SetHumanoidAvatarSource(new string('0', 32), 1));
        node.SetHumanoidAvatarSource(guid, 9000000);
        Assert.Null(Package(scene, 25).Nodes.Single().CopiedHumanDescription);
        var pose = new SceneSkeletonBone("OtherRoot", System.Numerics.Vector3.Zero,
            System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One);
        var data = new SceneHumanDescription([new SceneHumanBone("Pelvis", "Hips")], [pose], armTwist: .35f);
        node.SetHumanoidAvatarSource(guid, -1234567890123, 2, data);
        var copy = Package(scene, 25).Nodes.Single();
        var source = Assert.IsType<ResourceReference>(copy.HumanoidAvatarSource);
        Assert.Equal(guid, source.Guid);
        Assert.Equal(-1234567890123, source.FileId);
        Assert.Equal(2, source.Type);
        Assert.Null(copy.HumanoidAvatar);
        Assert.Null(copy.GenericAvatar);
        var description = Assert.IsType<SceneHumanDescription>(copy.CopiedHumanDescription);
        Assert.Equal("OtherRoot", description.Skeleton.Single().Name);
        Assert.Equal(.35f, description.ArmTwist);
        node.HumanoidAvatar = description.CreateAvatar("Local");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.HumanoidAvatar = null;
        node.SetGenericAvatarSource(guid, 9000000);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.ClearHumanoidAvatarSource();
        Assert.Null(node.CopiedHumanDescription);
        scene.Validate();
    }

    [Fact]
    public void GenericAvatarSourceIsAnExternalImporterDependency()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("rig", "Rig");
        const string guid = "1234567890abcdef1234567890abcdef";
        Assert.Throws<InvalidDataException>(() => node.SetGenericAvatarSource(guid, 0));
        Assert.Throws<InvalidDataException>(() => node.SetGenericAvatarSource(new string('0', 32), 1));
        Assert.Throws<InvalidDataException>(() => node.SetGenericAvatarSource(guid, 1, -1));
        node.SetGenericAvatarSource(guid, -1234567890123, 2);
        var copy = Package(scene, 23).Nodes.Single();
        var source = Assert.IsType<ResourceReference>(copy.GenericAvatarSource);
        Assert.Equal(guid, source.Guid);
        Assert.Equal(-1234567890123, source.FileId);
        Assert.Equal(2, source.Type);
        Assert.Null(copy.GenericAvatar);
        node.GenericAvatar = new SceneGenericAvatar("RigAvatar");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.ClearGenericAvatarSource();
        scene.Validate();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OptimizationPreservesSkeletonAndOptionalPaths(bool expose)
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("rig", "Rig");
        scene.AddNode("arm", "Arm", root.Id);
        scene.AddNode("tip", "Tip", "arm");
        string[] paths = expose ? ["Arm/Tip", "Missing"] : [];
        root.OptimizedHierarchyPaths = paths;
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        root.GenericAvatar = new SceneGenericAvatar("RigAvatar");
        var copy = Package(scene, 62);
        Assert.Equal(paths, copy.Roots.Single().OptimizedHierarchyPaths);
        Assert.Equal("arm", copy.Nodes.Single(n => n.Id == "tip").ParentId);
        Assert.Null(copy.Nodes.Single(n => n.Id == "arm").OptimizedHierarchyPaths);
        root.OptimizedHierarchyPaths = ["Arm\0Tip"];
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void GenericAvatarKeepsMotionNodeAndCullingWithoutClips()
    {
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig").GenericAvatar = new SceneGenericAvatar("RigAvatar", "Arm", true);
        scene.AddNode("arm", "Arm", "rig");
        var restored = Package(scene, 22);
        var rig = Assert.IsType<SceneGenericAvatar>(restored.Nodes.Single(n => n.Id == "rig").GenericAvatar);
        Assert.Equal("RigAvatar", rig.Name);
        Assert.Equal("Arm", rig.RootMotionTransform);
        Assert.True(rig.CullUpdateTransforms);
        Assert.Empty(restored.Animations);
        Assert.Throws<InvalidDataException>(() => new SceneGenericAvatar(""));
        Assert.Throws<NotSupportedException>(() => SceneYaml.Export(restored, "Rig.prefab"));
        Assert.Throws<NotSupportedException>(() => new Unilacrum.AssetBundle.PrefabPlan(restored,
            Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64));
    }

    [Fact]
    public void StaticColliderSharesMeshAndKeepsIdentityThroughYaml()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("body", "Body");
        node.MeshCollider = true;
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.MeshId = scene.AddMesh("triangle", [System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitX,
            System.Numerics.Vector3.UnitY], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("white", System.Numerics.Vector3.One).Id;
        var restored = Package(scene, 21);
        Assert.True(restored.Nodes.Single().MeshCollider);
        var plan = new Unilacrum.AssetBundle.PrefabPlan(restored, Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64);
        Assert.NotEqual(0, plan.Nodes["body"].MeshCollider);
        Assert.Equal(plan.Meshes["triangle"], plan.Nodes["body"].Mesh);
        var assets = SceneYaml.Export(restored, "Body.prefab").ToArray();
        var collider = assets[0].Content!.Documents.Single(d => d.ClassId == 64);
        var imported = SceneYaml.Import(assets[0].Content!, new ReferenceIndex(assets));
        var customized = UnityYamlFile.Parse(assets[0].Content!.Source.Replace("m_Convex: 0", "m_Convex: 1"));
        var customNode = SceneYaml.Import(customized, new ReferenceIndex(assets)).Document.Nodes.Single();
        Assert.False(customNode.MeshCollider);
        Assert.NotNull(customNode.GetComponent("MeshCollider"));
        // YAML assigns a new resource ID, while the mesh keeps its original display name.
        var copy = Package(imported.Document, 58);
        Assert.Equal("triangle", Assert.Single(copy.Meshes.Values).Name);
        Assert.True(copy.Nodes.Single().MeshCollider);
        Assert.Empty(copy.Nodes.Single().Components);
        var reexport = SceneYaml.Export(copy, "Body.prefab").ToArray();
        Assert.Equal(collider.FileId, reexport[0].Content!.Documents.Single(d => d.ClassId == 64).FileId);
        copy.Nodes.Single().MeshCollider = false;
        var removed = SceneYaml.Export(copy, "Body.prefab").ToArray();
        Assert.DoesNotContain(removed[0].Content!.Documents, d => d.ClassId == 64);
        SceneYaml.Import(removed[0].Content!, new ReferenceIndex(removed));
        node.SetDeformation([], [], [new SceneBlendFrame("shape", 100, new System.Numerics.Vector3[3])]);
        var withShape = Package(scene, 69).Nodes.Single();
        Assert.True(withShape.MeshCollider);
        Assert.Equal("shape", withShape.Deformation!.Frames.Single().Name);
    }

    [Fact]
    public void CameraAndLightShareAnOwnerWithDistinctComponentIds()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("rig", "Rig");
        node.Camera = new SceneCamera(false, false, .3f, 1000, 60, 5, 50, new(36, 24), default, 10, CameraGateFit.Horizontal);
        node.Light = new SceneLight(SceneLightKind.Point, System.Numerics.Vector3.One, 1, 10, 30, false);
        var target = Unilacrum.AssetBundle.BundleTarget.StandaloneWindows64;
        var ids = new Unilacrum.AssetBundle.PrefabPlan(scene, target).Nodes["rig"];
        Assert.True(ids.Camera > ids.Transform && ids.Light > ids.Camera);
        using var stream = new MemoryStream();
        Unilacrum.AssetBundle.PrefabBundleWriter.Write(stream, scene, "rig", target);
        Assert.True(stream.Length > 0);
    }

    [Fact]
    public void EmbeddedCameraPreservesLensAndRejectsLossyExports()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("camera", "Camera");
        var sensor = new System.Numerics.Vector2(36, 24);
        var shift = new System.Numerics.Vector2(.1f, -.2f);
        node.Camera = new SceneCamera(false, true, .1f, 1000, 26.99147f, 5, 50, sensor, shift, 10, CameraGateFit.Horizontal);
        var copy = Package(scene, 18);
        var camera = Assert.IsType<SceneCamera>(copy.Nodes.Single().Camera);
        Assert.True(camera.Physical);
        Assert.False(camera.Orthographic);
        Assert.Equal(sensor, camera.SensorSize);
        Assert.Equal(shift, camera.LensShift);
        Assert.Equal(CameraGateFit.Horizontal, camera.GateFit);
        Assert.Equal(50, camera.FocalLength);
        Assert.Equal(10, camera.FocusDistance);
        Assert.Throws<NotSupportedException>(() => SceneYaml.Export(copy, "Camera.prefab").ToArray());
        var plan = new Unilacrum.AssetBundle.PrefabPlan(copy, Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64);
        Assert.True(plan.Nodes["camera"].Camera > plan.Nodes["camera"].Transform);
        Assert.Throws<InvalidDataException>(() =>
            new SceneCamera(false, false, 10, 1, 60, 5, 50, sensor, shift, 10, CameraGateFit.None));
        Assert.Throws<InvalidDataException>(() =>
            new SceneCamera(false, false, 1, 10, float.NaN, 5, 50, sensor, shift, 10, CameraGateFit.None));
    }

    [Theory]
    [InlineData(-2f, 50f)]
    [InlineData(0f, 0f)]
    [InlineData(1f, -10f)]
    public void CameraPreservesImportedLensValues(float size, float focal)
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("camera", "Camera");
        node.Camera = new SceneCamera(true, false, 0, 1, 60, size, focal, new(36, 24), default, 1, CameraGateFit.None);
        var camera = Assert.IsType<SceneCamera>(Package(scene, 47).Nodes.Single().Camera);
        Assert.Equal(size, camera.OrthographicSize);
        Assert.Equal(focal, camera.FocalLength);
        Assert.Throws<InvalidDataException>(() =>
            new SceneCamera(false, true, .01f, 1, 60, size, 0, new(36, 24), default, 1, CameraGateFit.None));
    }

    [Fact]
    public void EmbeddedLightRoundTripsAndRejectsLossyExports()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("lamp", "Lamp");
        var color = new System.Numerics.Vector3(.25f, .5f, .75f);
        node.Light = new SceneLight(SceneLightKind.Spot, color, 1.75f, 3.5f, 48, true);
        var copy = Package(scene, 17);
        var light = Assert.IsType<SceneLight>(copy.Nodes.Single().Light);
        Assert.Equal(SceneLightKind.Spot, light.Kind);
        Assert.Equal(color, light.Color);
        Assert.Equal(1.75f, light.Intensity);
        Assert.Equal(3.5f, light.Range);
        Assert.Equal(48, light.SpotAngle);
        Assert.Equal(21.80208f, light.InnerSpotAngle);
        Assert.Equal(12f, new SceneLight(SceneLightKind.Spot, color, 1, 10, 12, false).InnerSpotAngle);
        Assert.True(light.HardShadows);
        Assert.Throws<NotSupportedException>(() => SceneYaml.Export(copy, "Lamp.prefab").ToArray());
        var plan = new Unilacrum.AssetBundle.PrefabPlan(copy, Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64);
        Assert.True(plan.Nodes["lamp"].Light > plan.Nodes["lamp"].Transform);
        Assert.Throws<InvalidDataException>(() => new SceneLight(SceneLightKind.Point, color, 1, float.NaN, 45, false));
        Assert.Throws<InvalidDataException>(() => new SceneLight((SceneLightKind)99, color, 1, 10, 45, false));
    }

    [Fact]
    public void EmbeddedVisibilityIsIndependentOfGameObjectActivity()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("unity:1:2", "Body");
        Assert.True(node.RendererEnabled);
        node.RendererEnabled = false;
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.MeshId = scene.AddMesh("m", [System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitX,
            System.Numerics.Vector3.UnitY], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("c", System.Numerics.Vector3.One).Id;
        var restored = Package(scene, 15);
        Assert.True(restored.Nodes.Single().Active);
        Assert.False(restored.Nodes.Single().RendererEnabled);
        var assets = SceneYaml.Export(restored, "Body.prefab").ToArray();
        var linked = SceneYaml.Import(assets[0].Content!, new ReferenceIndex(assets));
        Assert.False(linked.Document.Nodes.Single().LinkedRendering!.Enabled);
        Assert.True(linked.Document.Nodes.Single().Active);
    }

    [Fact]
    public void DefaultRendererDoesNotRaisePackageVersion()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("root", "Body");
        node.MeshId = scene.AddMesh("m", [System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitX,
            System.Numerics.Vector3.UnitY], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("c", System.Numerics.Vector3.One).Id;
        node.RendererEnabled = false;
        node.RendererEnabled = true;
        Assert.True(Package(scene, 1).Nodes.Single().RendererEnabled);
    }

    [Fact]
    public void AllSettingsPreserveIdentityUnknownFieldsAndEditableReferences()
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("unity:1:2", "Sun");
        root.AddComponent(108, 3, "Light");
        long id = 100000;
        foreach (var kind in Enum.GetValues<SceneSettingKind>())
            scene.AddSetting(kind, id++, Mapping(("m_Sun", Reference(3)),
                ("future", Sequence(Text("007"), Text("光"))), ("future", Text("duplicate"))));
        var input = SceneYaml.Export(scene, "Room.unity")[0].Content!;
        var imported = SceneYaml.Import(input);
        Assert.Empty(imported.Omissions);
        var copy = Package(imported.Document);
        Assert.Equal(4, copy.Settings.Count);
        foreach (var setting in copy.Settings)
        {
            var original = input.Documents.Single(d => d.FileId == setting.FileId);
            Assert.True(YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(original), setting.ToDocument()));
            Assert.Equal("3", setting.Properties["m_Sun"]["fileID"].Scalar);
        }
        copy.Settings[1].Properties.Values("future").First()[0].Scalar = "edited";
        var result = SceneYaml.Import(SceneYaml.Export(copy, "Room.unity")[0].Content!).Document;
        Assert.Equal("edited", result.Settings[1].Properties.Values("future").First()[0].Scalar);
        Assert.Equal("duplicate", result.Settings[1].Properties.Values("future").Last().Scalar);
        Assert.Throws<NotSupportedException>(() => SceneYaml.Export(copy, "Room.prefab"));
        var prefab = SceneYaml.Export(copy, "Room.prefab", omitSettings: true);
        Assert.Empty(SceneYaml.Import(prefab[0].Content!).Document.Settings);
        Assert.Equal(4, copy.Settings.Count);
    }

    [Fact]
    public void SettingsOnlySceneAndGeneratedIdentities()
    {
        var scene = new SceneDocument();
        scene.AddSetting(SceneSettingKind.RenderSettings, 100000, Mapping(("m_Fog", Text("1"))));
        var empty = SceneYaml.Import(SceneYaml.Export(scene, "Empty.unity")[0].Content!);
        Assert.Empty(empty.Document.Nodes);
        Assert.Single(empty.Document.Settings);
        scene.AddNode("external", "A");
        var file = SceneYaml.Export(scene, "Root.unity")[0].Content!;
        Assert.Equal(104, file.Documents.Single(d => d.FileId == 100000).ClassId);
        scene.AddSetting(SceneSettingKind.RenderSettings, 7, Mapping());
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void SettingsRejectInvalidHeadersAndSharedIds()
    {
        var bad = UnityYamlFile.Parse("--- !u!104 &7\nLightmapSettings: {}\n");
        Assert.Throws<InvalidDataException>(() => SceneYaml.Import(bad, allowLoss: true));
        var scene = new SceneDocument();
        scene.AddNode("unity:1:2", "Root");
        scene.AddSetting(SceneSettingKind.RenderSettings, 1, Mapping());
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void LinkedRendererPreservesSubassetsNullSlotsAndOverrides()
    {
        const string guid = "1234567890abcdef1234567890abcdef";
        var scene = new SceneDocument();
        var node = scene.AddNode("unity:1:2", "Root");
        node.AddComponent(33, 3, "MeshFilter", ("m_Mesh", Reference(-91, guid)));
        node.AddComponent(23, 4, "MeshRenderer", ("m_Enabled", Text("0")),
            ("m_Materials", Sequence(Reference(21, guid, 2), Reference(0), Reference(21, guid, 2))),
            ("m_ReceiveShadows", Text("0")), ("extra", Text("007")));
        scene.AddSetting(SceneSettingKind.RenderSettings, 5, Mapping());
        var file = SceneYaml.Export(scene, "R.unity")[0];
        var input = SceneYaml.Import(file.Content!);
        Assert.Empty(input.Omissions);
        Assert.Equal(LinkReason.MultipleOrNoMaterials, input.LinkedRenderers[node.Id]);
        var copy = Package(input.Document);
        var link = copy.Nodes[0].LinkedRendering!;
        Assert.False(link.Enabled);
        Assert.Equal(-91, link.Mesh!.FileId);
        Assert.Equal(guid, link.Mesh.Guid);
        Assert.Equal(3, link.Mesh.Type);
        Assert.Equal(new long[] { 21, 0, 21 }, link.Materials.Select(m => m.FileId));
        Assert.True(link.Materials.ElementAt(1).IsNull);
        var index = new ReferenceIndex(new[] { file });
        Assert.Equal(ReferenceStatus.MissingGuid, index.Resolve(file, link.Mesh).Status);
        link.Materials.First().Properties["fileID"].Scalar = "123";
        var restored = SceneYaml.Import(SceneYaml.Export(copy, "R.unity")[0].Content!).Document.Nodes[0].LinkedRendering!;
        Assert.Equal(new long[] { 123, 0, 21 }, restored.Materials.Select(m => m.FileId));
        Assert.Equal("007", restored.Renderer!.Properties["extra"].Scalar);
        Assert.Equal("0", restored.Renderer.Properties["m_ReceiveShadows"].Scalar);
    }

    [Theory]
    [InlineData(LinkReason.MaterialFormat)]
    [InlineData(LinkReason.MeshFormat)]
    [InlineData(LinkReason.MaterialReference)]
    [InlineData(LinkReason.Disabled)]
    public void UnsupportedProjectionKeepsBothDocuments(LinkReason reason)
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("unity:1:2", "Root");
        node.MeshId = scene.AddMesh("m", [System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitX,
            System.Numerics.Vector3.UnitY], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("c", System.Numerics.Vector3.One).Id;
        var exported = SceneYaml.Export(scene, "Linked.prefab");
        var assets = new List<UnityAsset>();
        foreach (var asset in exported)
        {
            var text = asset.Content!.Source;
            if (reason == LinkReason.MaterialReference && asset.Path.EndsWith(".mat")) continue;
            if (reason == LinkReason.MaterialFormat) text = text.Replace("fileID: 10755", "fileID: 12345");
            if (reason == LinkReason.MeshFormat) text = text.Replace("m_MeshCompression: 0", "m_MeshCompression: 1");
            if (reason == LinkReason.Disabled) text = text.Replace("m_Enabled: 1", "m_Enabled: 0");
            assets.Add(new UnityAsset(asset.Path, UnityYamlFile.Parse(text), asset.Metadata));
        }
        var input = assets[0].Content!;
        var imported = SceneYaml.Import(input, new ReferenceIndex(assets));
        Assert.Equal(reason, imported.LinkedRenderers[node.Id]);
        Assert.Empty(imported.Omissions);
        Assert.Empty(imported.Document.Meshes);
        Assert.Empty(imported.Document.Materials);
        var output = SceneYaml.Export(imported.Document, "Copy.prefab").Single().Content!;
        foreach (var doc in input.Documents.Where(d => d.ClassId is 23 or 33))
            Assert.True(YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(doc),
                YamlProtobuf.ToDocument(output.Documents.Single(d => d.FileId == doc.FileId))));
    }

    [Fact]
    public void InvalidReferencesCannotBeReportedAsSuccessfulLinks()
    {
        var scene = new SceneDocument();
        scene.AddNode("root", "Root").AddComponent(33, 3, "MeshFilter",
            ("m_Mesh", Mapping(("fileID", Text("bad")))));
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }
}
