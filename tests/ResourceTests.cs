// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Numerics;
using Unilacrum;
using Xunit;

public class ResourceTests
{
    private static readonly Vector3[] Points = [Vector3.Zero, Vector3.UnitY, Vector3.UnitX];

    [Fact]
    public void ExplicitRendererPreservesAnUnweightedBonePalette()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Body");
        node.MeshId = scene.AddMesh("body", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        var bone = scene.AddNode("arm", "Arm", node.Id);
        var palette = new[] { new SceneBone(bone.Id, Matrix4x4.Identity) };
        node.SetDeformation(palette, [], [], bone.Id);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        var bounds = new SceneBounds(Vector3.Zero, Vector3.One);
        node.SetDeformation(palette, [], [], bone.Id, new SceneSkinnedRenderer(bounds, bounds, true));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 63).Roots.Single().Deformation!;
        Assert.Equal(bone.Id, copy.RootBoneId);
        Assert.Equal(Matrix4x4.Identity, Assert.Single(copy.Bones).BindPose);
        Assert.Empty(copy.Influences);
    }

    [Fact]
    public void ClipBoundsSurvivePlaybackChangesAndCanBeCleared()
    {
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        var bounds = new SceneBounds(new Vector3(-3, 1, 2), new Vector3(4, 5, 0));
        var clip = new SceneAnimation("Move", 0, 1, 30, []);
        scene.AddAnimation(clip.WithPlayback(true, ClipWrap.Once, bounds));
        scene.AddAnimation(clip);
        scene.SetPlayback(0, true, ClipWrap.Loop);
        scene.SetPlayback(1, true, ClipWrap.Once, bounds);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 66);
        Assert.All(copy.Animations, c => Assert.Equal(bounds, c.LocalBounds));
        copy.SetPlayback(1, false, ClipWrap.Default, default);
        using var cleared = new MemoryStream();
        ScenePackage.Write(cleared, copy);
        Assert.Equal(default(SceneBounds), ReadPackage(cleared, 66).Animations[1].LocalBounds);
    }

    [Fact]
    public void LegacyPlayersKeepClipOrderAndAllowSameNamesOnSeparateNodes()
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("root", "Root");
        var arm = scene.AddNode("arm", "Arm", root.Id);
        var body = scene.AddNode("body", "Body", root.Id);
        root.LegacyPlayer = new SceneLegacyPlayer([], true);
        arm.LegacyPlayer = new SceneLegacyPlayer([2, 0], false);
        body.LegacyPlayer = new SceneLegacyPlayer([1], false);
        foreach (string name in new[] { "Motion", "Motion", "Idle" })
            scene.AddAnimation(new SceneAnimation(name, 0, 1, 30, []).WithPlayback(true, ClipWrap.Once));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 61).Nodes.ToDictionary(n => n.Id, n => n.LegacyPlayer!);
        Assert.True(copy["root"].BasedOnRenderers);
        Assert.Empty(copy["root"].Clips);
        Assert.False(copy["arm"].BasedOnRenderers);
        Assert.Equal(new[] { 2, 0 }, copy["arm"].Clips);
        Assert.Equal(new[] { 1 }, copy["body"].Clips);

        scene.AddAnimation(new SceneAnimation("Generic", 0, 1, 30, []));
        foreach (var invalid in new[] { new[] { -1 }, new[] { 4 }, new[] { 3 }, new[] { 0, 1 } })
        {
            arm.LegacyPlayer = new SceneLegacyPlayer(invalid, false);
            Assert.Throws<InvalidDataException>(() => scene.Validate());
        }
    }

    [Theory]
    [InlineData(ClipWrap.Default, 1, 0)]
    [InlineData(ClipWrap.Once, 1, 0)]
    [InlineData(ClipWrap.Loop, .25, .75)]
    [InlineData(ClipWrap.PingPong, .75, .25)]
    [InlineData(ClipWrap.ClampForever, 1, 0)]
    public void LegacyWrapSurvivesEmptyEditorCapture(ClipWrap mode, double after, double before)
    {
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        var source = new SceneAnimation("motion", 0, 1, 30, []);
        scene.AddAnimation(source);
        scene.SetPlayback(0, true, mode);
        scene.SetImportedCurves(0, []);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = Assert.Single(ReadPackage(bytes, 60).Animations);
        Assert.True(copy.Legacy);
        Assert.True(copy.HasImportedCurves);
        Assert.Empty(copy.ImportedCurves);
        Assert.False(source.HasImportedCurves);
        Assert.Equal(mode, copy.WrapMode);
        Assert.False(copy.LoopTime);
        Assert.Equal(after, copy.PlaybackTime(1.25).Time);
        Assert.Equal(before, copy.PlaybackTime(-.25).Time);
        Assert.Throws<InvalidDataException>(() => source.WithPlayback(true, (ClipWrap)3));
    }

    [Fact]
    public void SkinnedNodeRetainsASeparateMeshFilterReference()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Arm");
        node.MeshId = scene.AddMesh("skin", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        node.RetainedMeshFilterId = scene.AddMesh("filter", Points, [0, 1, 2]).Id;
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetDeformation([new SceneBone(node.Id, Matrix4x4.Identity)],
            Enumerable.Range(0, 3).Select(i => new SceneInfluence(i, 0, 1)), []);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 68).Roots.Single();
        Assert.Equal("filter", copy.RetainedMeshFilterId);
        Assert.Equal("skin", copy.MeshId);
        node.RetainedMeshFilterId = "missing";
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void ColliderRequiresBoneFreeGeometryOrASeparateMeshFilter()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Body");
        node.MeshId = scene.AddMesh("body", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        node.MeshCollider = true;
        node.SetDeformation([new SceneBone(node.Id, Matrix4x4.Identity)],
            Enumerable.Range(0, 3).Select(i => new SceneInfluence(i, 0, 1)), []);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.RetainedMeshFilterId = scene.AddMesh("filter", Points, [0, 1, 2]).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 69);
        Assert.True(copy.Roots.Single().MeshCollider);
        var plan = new Unilacrum.AssetBundle.PrefabPlan(copy, Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64);
        var refs = plan.Nodes[node.Id];
        Assert.Equal(refs.FilterMesh, plan.Meshes["filter"]);
        Assert.NotEqual(refs.Mesh, refs.FilterMesh);
        Assert.Equal(3, new[] { refs.MeshFilter, refs.MeshCollider, refs.SkinnedMeshRenderer }
            .Where(id => id != 0).Distinct().Count());
    }

    [Fact]
    public void MeshFilterCanRetainBlendShapesWithoutSkinning()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Face");
        node.MeshId = scene.AddMesh("face", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        var bounds = new SceneBounds(Vector3.One, Vector3.One);
        Assert.Throws<InvalidDataException>(() => node.SetStaticBlendShapes([], bounds));
        node.SetStaticBlendShapes([new SceneBlendFrame("Smile", 100, [Vector3.Zero, Vector3.One, Vector3.Zero])], bounds);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 67);
        var deformation = copy.Roots.Single().Deformation!;
        Assert.Equal(bounds, deformation.StaticMeshBounds);
        Assert.Null(deformation.Renderer);
        Assert.Equal(Vector3.One, deformation.Frames.Single().DeltaVertices[1]);
        var target = Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64;
        var plan = new Unilacrum.AssetBundle.PrefabPlan(copy, target);
        Assert.NotEqual(0, plan.Nodes[node.Id].MeshFilter);
        Assert.Equal(0, plan.Nodes[node.Id].SkinnedMeshRenderer);
        using var bundle = new MemoryStream();
        Unilacrum.AssetBundle.PrefabBundleWriter.Write(bundle, copy, "face", target);
        Assert.True(bundle.Length > 0);
    }

    [Fact]
    public void SkinnedRendererKeepsIndependentBoundsAndFlags()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Body");
        node.MeshId = scene.AddMesh("body", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        var mesh = new SceneBounds(Vector3.One, new Vector3(1, 2, 3));
        var local = new SceneBounds(new Vector3(-2, 4, 6), new Vector3(4, 5, 0));
        node.SetDeformation([], [], [new SceneBlendFrame("Smile", 100, new Vector3[3])], null,
            new SceneSkinnedRenderer(mesh, local, false, false, SceneSkinQuality.Bone2));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = Assert.Single(ReadPackage(bytes, 59).Roots).Deformation!.Renderer!;
        Assert.Equal(mesh, copy.MeshBounds);
        Assert.Equal(local, copy.LocalBounds);
        Assert.False(copy.UpdateWhenOffscreen);
        Assert.False(copy.SkinnedMotionVectors);
        Assert.Equal(SceneSkinQuality.Bone2, copy.Quality);
        Assert.Throws<InvalidDataException>(() => new SceneBounds(Vector3.Zero, -Vector3.UnitY));
        Assert.Throws<InvalidDataException>(() => new SceneBounds(new Vector3(float.NaN), Vector3.One));
        Assert.Throws<InvalidDataException>(() => new SceneSkinnedRenderer(mesh, local, true, true, (SceneSkinQuality)3));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void MeshStorageSurvivesPackageAndYaml(bool readable, bool wide)
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Body");
        node.MeshId = scene.AddMesh("body", Points, [0, 1, 2], null, null, null, null, null, null, null,
            readable, wide, "Body: 表示名").Id;
        node.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var restored = ReadPackage(bytes, 58);
        var assets = Unilacrum.Yaml.SceneYaml.Export(restored, "Body.prefab");
        var imported = Unilacrum.Yaml.SceneYaml.Import(assets[0].Content, new Unilacrum.Yaml.ReferenceIndex(assets));
        Assert.Empty(imported.Diagnostics);
        foreach (var copy in new[] { restored, imported.Document })
        {
            var mesh = Assert.Single(copy.Meshes.Values);
            Assert.Equal("Body: 表示名", mesh.Name);
            Assert.Equal(readable, mesh.IsReadable);
            Assert.Equal(wide, mesh.Uses32BitIndices);
            Assert.Equal(Points, mesh.Vertices);
            Assert.Equal(new[] { 0, 1, 2 }, mesh.Triangles);
        }
    }

    [Fact]
    public void AttachingEditorCurvesUpdatesOnlySlicesSharingTheSamePreview()
    {
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        var slice = new SceneAnimation("clip", 1, 1, 1, []);
        var source = new SceneAnimation("take", 0, 3, 1, []);
        scene.AddAnimation(slice.WithAdditiveReference(.25, source));
        scene.AddAnimation(slice.WithAdditiveReference(2.75, source));
        scene.AddAnimation(slice.WithAdditiveReference(1.5));
        var curve = new BoundCurve("", "UnityEngine.Transform",
            new AnimatorCurve("m_LocalPosition.x", [new AnimatorKey(.5, 1, 0, 0)]));
        scene.SetImportedCurves(0, [curve], [curve]);
        Assert.Empty(source.ImportedCurves);
        Assert.Empty(scene.Animations[1].ImportedCurves);
        Assert.Same(scene.Animations[0].AdditiveReference.Source, scene.Animations[1].AdditiveReference.Source);
        Assert.Throws<InvalidDataException>(() => scene.SetImportedCurves(2, [curve], [curve]));
        Assert.Empty(scene.Animations[2].ImportedCurves);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var saved = ReadPackage(bytes, 55).Animations;
        Assert.Single(saved[0].ImportedCurves);
        var preview = saved[0].AdditiveReference.Source;
        Assert.Single(preview.ImportedCurves);
        Assert.Same(preview, saved[1].AdditiveReference.Source);
        Assert.Equal(2.75, saved[1].AdditiveReference.Frame);
        Assert.Same(saved[2], saved[2].AdditiveReference.Source);
    }

    [Fact]
    public void MirroringAndFootHeightAreIndependentClipSettings()
    {
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        foreach (var (mirror, feet) in new[] { (true, false), (false, true), (true, true) })
        {
            var settings = new RootMotionSettings(false, false, false, false, true, false, 0, 0, mirror, feet);
            scene.AddAnimation(new SceneAnimation($"clip{scene.Animations.Count}", 0, 1, 1, [], null,
                "", true, null, null, null, null, null, null, settings));
        }
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var saved = ReadPackage(bytes, 57).Animations;
        Assert.Equal(new[] { true, false, true }, saved.Select(a => a.RootSettings.Mirror));
        Assert.Equal(new[] { false, true, true }, saved.Select(a => a.RootSettings.HeightFromFeet));
    }

    [Fact]
    public void HumanRootDisplacementRoundTripsAndInterpolatesIndependentlyOfBody()
    {
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        var pose = new SceneHumanPose(Vector3.UnitY, Quaternion.Identity, [0]);
        var start = new SceneHumanRoot(Vector3.Zero, Quaternion.Identity);
        var end = new SceneHumanRoot(Vector3.UnitX, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
        var motion = new SceneHumanMotion(["Jaw Close"], [pose, pose], [], [start, end]);
        scene.AddAnimation(new SceneAnimation("walk", 0, 1, 1, []).WithHumanMotion(motion));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var saved = Assert.Single(ReadPackage(bytes, 56).Animations);
        var middle = saved.SampleHumanRoot(.5);
        Assert.Equal(Vector3.UnitX / 2, middle.Position);
        Assert.Equal(MathF.Sin(MathF.PI / 8), middle.Rotation.Y, 5);
        Assert.Equal(Vector3.UnitY, saved.SampleHumanPose(.5).BodyPosition);
        Assert.Equal(end.Position, saved.SampleHumanRoot(2).Position);
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["Jaw Close"], [pose], [], [start, end]));
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["Jaw Close"], [pose], [], [default]));
        Assert.Throws<InvalidDataException>(() => new SceneHumanRoot(Vector3.Zero, default));
    }

    [Fact]
    public void ImportedCurvesKeepComponentPathsAndKeyMetadata()
    {
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        var clip = new SceneAnimation("motion", 0, 1, 30, []);
        var curve = new AnimatorCurve("m_Enabled", [
            new AnimatorKey(0, 1, 0, float.PositiveInfinity, 17, CurveWeights.In, .2f),
            new AnimatorKey(1, 0, 0, 0)
        ], CurveWrap.Once, CurveWrap.Default);
        scene.AddAnimation(clip);
        scene.SetImportedCurves(0, [
            new BoundCurve("Body", "UnityEngine.MeshRenderer", curve, true),
            new BoundCurve("Head", "UnityEngine.MeshRenderer", curve, true)
        ]);
        Assert.Empty(clip.ImportedCurves);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var bindings = Assert.Single(ReadPackage(bytes, 55).Animations).ImportedCurves;
        Assert.Equal(new[] { "Body", "Head" }, bindings.Select(b => b.Path));
        Assert.True(bindings[0].Discrete);
        Assert.Equal("UnityEngine.MeshRenderer", bindings[0].ComponentType);
        Assert.Equal("m_Enabled", bindings[0].Curve.Name);
        Assert.Equal(CurveWrap.Once, bindings[0].Curve.PreWrap);
        Assert.Equal(CurveWrap.Default, bindings[0].Curve.PostWrap);
        Assert.Equal(17, bindings[0].Curve.Keys[0].TangentMode);
        Assert.Equal(.2f, bindings[0].Curve.Keys[0].InWeight);
        Assert.Equal(1f, bindings[0].Curve.Evaluate(.9));
        Assert.Throws<InvalidDataException>(() => new BoundCurve("", "", curve));
    }

    [Fact]
    public void EmptyMeshRetainsRendererThroughPackage()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Empty");
        node.MeshId = scene.AddMesh("empty", [], []).Id;
        node.MaterialId = scene.AddMaterial("mat", Vector3.One).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var restored = ReadPackage(bytes, 54);
        var mesh = restored.Meshes[Assert.Single(restored.Nodes).MeshId];
        Assert.Empty(mesh.Vertices);
        Assert.Empty(mesh.Triangles);
        Assert.Equal(0, Assert.Single(mesh.SubMeshIndexCounts));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("bad", [], [0, 1, 2]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("bad", Points, []));
    }

    [Fact]
    public void QuadSubMeshesPreserveTriangleFallbackAndValidatePairs()
    {
        var scene = new SceneDocument();
        SceneMesh Add(int[] indices, int[] quads) =>
            scene.AddMesh("mixed", [.. Points, Vector3.One], indices, null, null, null, null,
                [3, 6], null, quads);
        int[] valid = [0, 1, 2, 0, 1, 2, 0, 2, 3];
        Assert.Throws<InvalidDataException>(() => Add(valid, [0]));
        Assert.Throws<InvalidDataException>(() => Add(valid, [2]));
        Assert.Throws<InvalidDataException>(() => Add(valid, [1, 1]));
        Assert.Throws<InvalidDataException>(() => Add([0, 1, 2, 0, 1, 2, 0, 1, 3], [1]));
        Add(valid, [1]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var mesh = ReadPackage(bytes, 53).Meshes["mixed"];
        Assert.Equal(1, Assert.Single(mesh.QuadSubMeshes));
        Assert.Equal(valid, mesh.Triangles);
    }

    [Fact]
    public void MaterialAnimationRoundTripsRendererChannelsAndChecksSlots()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("body", "Body");
        node.MeshId = scene.AddMesh("triangle", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        static PropertyTrack Track(int slot) =>
            new("body", AnimatedProperty.MaterialAlpha, [.8f, .3f], [0, 1], [.5f, .5f], materialSlot: slot);
        static SceneAnimation Clip(string name, params PropertyTrack[] tracks) =>
            new(name, 0, 1, 1, [], null, "", false, null, tracks);
        scene.AddAnimation(Clip("fade", Track(0),
            new PropertyTrack("body", AnimatedProperty.EmissionGreen, [0, 2], [], [], materialSlot: 0)));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var restored = ReadPackage(bytes, 52);
        var clip = Assert.Single(restored.Animations);
        Assert.Equal(0, clip.Properties[0].MaterialSlot);
        Assert.Equal(AnimatedProperty.MaterialAlpha, clip.Properties[0].Property);
        Assert.Equal(.76875f, clip.Sample(clip.Properties[0], .25), 5);
        Assert.Equal(1f, clip.Sample(clip.Properties[1], .5));
        Assert.Throws<InvalidDataException>(() => Clip("duplicate", Track(0), Track(0)));
        Assert.Throws<InvalidDataException>(() => new PropertyTrack("body", AnimatedProperty.MaterialRed, [1, 0]));
        restored.AddAnimation(Clip("missing", Track(1)));
        Assert.Throws<InvalidDataException>(() => restored.Validate());
    }

    [Fact]
    public void ConstraintAnimationDistinguishesComponentsAndSourceSlots()
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("root", "Rig");
        var a = root.CreateChild("A");
        var b = root.CreateChild("B");
        root.SetConstraints([
            new SceneConstraint(ConstraintKind.Position, ConstraintAxes.All, true, 1,
                Vector3.Zero, Vector3.Zero, [(a.Id, 1f), (b.Id, 0f)]),
            new SceneConstraint(ConstraintKind.Scale, ConstraintAxes.All, true, 1,
                Vector3.One, Vector3.Zero, [(b.Id, 1f)])
        ]);
        static PropertyTrack Track(int component, int source) =>
            new("root", AnimatedProperty.ConstraintSourceWeight, [0, 1], [], [], component, source);
        static SceneAnimation Clip(params PropertyTrack[] tracks) =>
            new("motion", 0, 1, 1, [], null, "", false, null, tracks);
        Assert.Throws<InvalidDataException>(() => Clip(Track(0, 0), Track(0, 0)));
        scene.AddAnimation(Clip(Track(0, 0), Track(0, 1), Track(1, 0)));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 51);
        var clip = Assert.Single(copy.Animations);
        Assert.Equal(new[] { (0, 0), (0, 1), (1, 0) }, clip.Properties.Select(t => (t.ConstraintIndex, t.SourceIndex)));
        Assert.Equal(.5f, clip.Sample(clip.Properties[1], .5));
        copy.AddAnimation(new SceneAnimation("missing", 0, 1, 1, [], null, "", false, null, [Track(1, 1)]));
        Assert.Throws<InvalidDataException>(() => copy.Validate());
    }

    [Fact]
    public void ParentAndAimConstraintsPreservePerSourceOffsetsAndWorldUp()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Rig");
        var owner = root.CreateChild("Constrained");
        var source = root.CreateChild("Source");
        var parent = new ParentSettings(ConstraintAxes.Y, new Vector3(10, 20, 30),
            [(Vector3.UnitX, new Vector3(410, -40, 30)), (Vector3.UnitY, Vector3.UnitZ)]);
        SceneConstraint Aim(string upId) => new(ConstraintKind.Aim, ConstraintAxes.All, true, .8f,
            Vector3.Zero, Vector3.One, [(source.Id, 1f)], aim: new AimSettings(-Vector3.UnitX, Vector3.UnitY,
                Vector3.UnitZ, ConstraintWorldUp.ObjectRotationUp, upId));
        owner.SetConstraints([
            new SceneConstraint(ConstraintKind.Parent, ConstraintAxes.Z, true, 1, Vector3.UnitY, Vector3.Zero,
                [(source.Id, .25f), (root.Id, .75f)], parent),
            Aim(root.Id)
        ]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 50).Nodes.Single(n => n.Id == owner.Id).Constraints;
        var restored = copy[0].Parent!;
        Assert.Equal(parent.RotationAxes, restored.RotationAxes);
        Assert.Equal(parent.RotationAtRest, restored.RotationAtRest);
        Assert.Equal(parent.Offsets, restored.Offsets);
        var aim = copy[1].Aim!;
        Assert.Equal(root.Id, aim.WorldUpId);
        Assert.Equal(ConstraintWorldUp.ObjectRotationUp, aim.WorldUpType);
        Assert.Equal(-Vector3.UnitX, aim.Direction);
        Assert.Equal(Vector3.UnitY, aim.Up);
        Assert.Equal(Vector3.UnitZ, aim.WorldUp);
        Assert.Throws<InvalidDataException>(() => new SceneConstraint(ConstraintKind.Parent, ConstraintAxes.All,
            true, 1, Vector3.Zero, Vector3.Zero, [(source.Id, 1f)], parent));
        owner.SetConstraints([Aim("missing")]);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void TransformConstraintsPreserveSourcesAxesAndOffsets()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Rig");
        var a = root.CreateChild("A");
        var b = root.CreateChild("B");
        var owner = root.CreateChild("Owner");
        owner.SetConstraints([
            new SceneConstraint(ConstraintKind.Position, ConstraintAxes.X | ConstraintAxes.Z, true, .65f,
                Vector3.UnitY, Vector3.One, [(b.Id, .3f), (a.Id, .7f)]),
            new SceneConstraint(ConstraintKind.Rotation, ConstraintAxes.All, false, 1,
                Vector3.Zero, new Vector3(10, -20, -30), [(a.Id, 1f)])
        ]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var constraints = ReadPackage(bytes, 49).Nodes.Single(n => n.Id == owner.Id).Constraints;
        Assert.Equal(2, constraints.Count);
        Assert.Equal(ConstraintAxes.X | ConstraintAxes.Z, constraints[0].Axes);
        Assert.Equal(owner.Constraints[0].Sources, constraints[0].Sources);
        Assert.Equal(.65f, constraints[0].Weight);
        Assert.Equal(Vector3.UnitY, constraints[0].AtRest);
        Assert.False(constraints[1].Active);
        Assert.Equal(new Vector3(10, -20, -30), constraints[1].Offset);
        Assert.Throws<InvalidDataException>(() => new SceneConstraint(ConstraintKind.Scale,
            ConstraintAxes.All, true, 1, Vector3.One, Vector3.Zero, [(a.Id, float.NaN)]));
        owner.SetConstraints([new SceneConstraint(ConstraintKind.Position, ConstraintAxes.All, true, 1,
            Vector3.Zero, Vector3.Zero, [("missing", 1f)])]);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        owner.SetConstraints([]);
        scene.Validate();
    }

    [Fact]
    public void LookAtPreservesReferencesAndRejectsMissingNodes()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Rig");
        var target = root.CreateChild("Target");
        var up = root.CreateChild("Up");
        var camera = root.CreateChild("Camera");
        camera.LookAt = new SceneLookAt(target.Id, up.Id);
        var rolled = root.CreateChild("Rolled");
        rolled.LookAt = new SceneLookAt(target.Id, roll: -37);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 48);
        var aim = copy.Nodes.Single(n => n.Id == camera.Id).LookAt!;
        Assert.Equal(target.Id, aim.TargetId);
        Assert.Equal(up.Id, aim.UpId);
        Assert.Equal(-37, copy.Nodes.Single(n => n.Id == rolled.Id).LookAt!.Roll);
        Assert.Throws<InvalidDataException>(() => new SceneLookAt(target.Id, roll: float.NaN));
        camera.LookAt = new SceneLookAt("missing");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        camera.LookAt = new SceneLookAt(target.Id, "missing");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        camera.LookAt = null;
        scene.Validate();
    }

    [Fact]
    public void LodGroupsPreserveRendererReferencesAndRejectMissingMeshes()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Group");
        var near = root.CreateChild("Near");
        var far = root.CreateChild("Far");
        near.MeshId = far.MeshId = scene.AddMesh("triangle", Points, [0, 1, 2]).Id;
        near.MaterialId = far.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
        root.SetLods([new(.25f, [near.Id]), new(.01f, [far.Id])]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 46).Roots.Single();
        Assert.Equal(2, copy.Lods.Count);
        Assert.Equal(.25f, copy.Lods[0].ScreenRelativeTransitionHeight);
        Assert.Equal(near.Id, Assert.Single(copy.Lods[0].RendererIds));
        Assert.Equal(far.Id, Assert.Single(copy.Lods[1].RendererIds));
        Assert.Throws<InvalidDataException>(() => new SceneLod(float.NaN, [far.Id]));
        Assert.Throws<InvalidDataException>(() => new SceneLod(float.PositiveInfinity, [far.Id]));
        Assert.Throws<InvalidDataException>(() => new SceneLod(.5f, [far.Id, far.Id]));
        Assert.Throws<InvalidDataException>(() => root.SetLods(Enumerable.Repeat(copy.Lods[0], 9)));
        root.SetLods([new(.1f, [root.Id])]);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        root.SetLods([]);
        scene.Validate();
    }

    [Fact]
    public void EmbeddedRgbaTextureKeepsMipLevelsAndSharedBinding()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Grid");
        scene.AddMesh("triangle", Points, [0, 1, 2]);
        var binding = new SceneTextureBinding("grid", "DiffuseColor", "Grid.png", "UVMap", Matrix3x2.Identity);
        foreach (var name in new[] { "left", "right" })
        {
            var node = root.CreateChild(name);
            node.MeshId = "triangle";
            node.MaterialId = scene.AddMaterial(name, Vector3.One, [binding]).Id;
        }
        var target = Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64;
        Assert.Throws<NotSupportedException>(() => new Unilacrum.AssetBundle.PrefabPlan(scene, target));
        var pixels = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        scene.AddTexture("grid", "Grid", 2, 2, pixels, 2, true, TextureWrap.Clamp, TextureWrap.Mirror,
            TextureFilter.Trilinear, 4, -.5f);
        pixels[0] = 42;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 36 }, prefix);
        }
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var image = copy.Textures["grid"];
        Assert.Equal("Grid", image.Name);
        Assert.Equal((2, 2, 2, true), (image.Width, image.Height, image.MipCount, image.Linear));
        Assert.Equal((TextureWrap.Clamp, TextureWrap.Mirror, TextureFilter.Trilinear, 4, -.5f),
            (image.WrapU, image.WrapV, image.Filter, image.Aniso, image.MipBias));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (byte)i), image.Rgba32.ToArray());
        var plan = new Unilacrum.AssetBundle.PrefabPlan(copy, target);
        Assert.Equal("grid", Assert.Single(plan.Textures).Key);
        using var bundle = new MemoryStream();
        Unilacrum.AssetBundle.PrefabBundleWriter.Write(bundle, copy, "grid", target);
        Assert.True(bundle.Length > 0);
        Assert.Throws<InvalidDataException>(() => copy.AddTexture("grid", "Other", 1, 1, new byte[4]));
    }

    [Fact]
    public void RejectsInvalidTextureDataBeforeRegistration()
    {
        var scene = new SceneDocument();
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 0, 1, []));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 1, 1, new byte[8], 2));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", int.MaxValue, int.MaxValue, []));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 2, 2, new byte[16], 2));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 1, 1, new byte[4], mipBias: float.NaN));
        Assert.Empty(scene.Textures);
    }

    [Fact]
    public void TransparentRenderingCanKeepFullOpacity()
    {
        var scene = new SceneDocument();
        scene.AddStandardMaterial("glass", Vector3.One, 0, forceTransparent: true);
        scene.AddStandardMaterial("opaque", Vector3.One, 0);
        scene.AddStandardMaterial("faded", Vector3.One, 0, opacity: .5f);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 45);
        Assert.Equal(1f, copy.Materials["glass"].Opacity);
        Assert.True(copy.Materials["glass"].IsTransparent);
        Assert.False(copy.Materials["opaque"].IsTransparent);
        Assert.True(copy.Materials["faded"].IsTransparent);
    }

    [Theory]
    [InlineData("NormalMap", -1f)]
    [InlineData("Bump", 0f)]
    [InlineData("NormalMap", 2f)]
    public void NormalMapPreservesSignedScale(string property, float scale)
    {
        var scene = new SceneDocument();
        var binding = new SceneTextureBinding("grid", property, "Grid.png", "UVMap", Matrix3x2.Identity);
        scene.AddStandardMaterial("mapped", Vector3.One, .5f, scale, [binding]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 44);
        var mapped = copy.Materials["mapped"];
        Assert.Equal(scale, mapped.NormalScale);
        Assert.Equal(property, Assert.Single(mapped.Textures).Property);
        Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, 0, float.NaN, [binding]));
        Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, 0, 1, []));
        Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, 0, 1, [binding, binding]));
    }

    [Fact]
    public void MaterialTilingPreservesTheOriginalAffineTransform()
    {
        var scene = new SceneDocument();
        var matrix = Matrix3x2.CreateRotation(.5f);
        var transform = new Vector4(-2, 0, .25f, -.125f);
        var binding = new SceneTextureBinding("grid", "DiffuseColor", "Grid.png", "UVMap", matrix, transform);
        scene.AddMaterial("texture", Vector3.One, [binding]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 43);
        var saved = Assert.Single(copy.Materials["texture"].Textures);
        Assert.Equal(matrix, saved.UVToTexture);
        Assert.Equal(new Matrix3x2(-2, 0, 0, 0, .25f, -.125f), saved.MaterialUVTransform);
        Assert.Throws<InvalidDataException>(() => new SceneTextureBinding(
            "grid", "DiffuseColor", "Grid.png", "UVMap", matrix, new Vector4(float.NaN)));
    }

    [Fact]
    public void TextureBindingsAndOpacitySurviveExchange()
    {
        var scene = new SceneDocument();
        var matrix = Matrix3x2.CreateRotation(.3f) * Matrix3x2.CreateTranslation(1, 2);
        var binding = new SceneTextureBinding("a", "DiffuseColor", "image.png", "uv", matrix, true, false, true);
        scene.AddMaterial("mat", Vector3.One, [binding], .25f);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var material = copy.Materials["mat"];
        Assert.Equal(.25f, material.Opacity);
        var texture = Assert.Single(material.Textures);
        Assert.Equal(("a", "DiffuseColor", "image.png", "uv"),
            (texture.Id, texture.Property, texture.FileName, texture.UVSet));
        Assert.Equal(matrix, texture.UVToTexture);
        Assert.Equal(matrix, texture.MaterialUVTransform);
        Assert.True(texture.ClampU && !texture.ClampV && texture.Embedded);
        Assert.Throws<NotSupportedException>(() => Unilacrum.Yaml.SceneYaml.Export(copy, "Image.prefab"));
        Assert.Throws<InvalidDataException>(() => scene.AddMaterial("bad", Vector3.One, [], float.NaN));
        Assert.Throws<InvalidDataException>(() => new SceneTextureBinding("a", "p", "../image.png", "", matrix));
        Assert.Throws<InvalidDataException>(() => new SceneTextureBinding("a", "p", "a.png", "", Matrix3x2.CreateScale(float.NaN)));
    }

    [Fact]
    public void ExternalMaterialSurvivesPackageAndYamlWithoutCreatingMaterialAsset()
    {
        const string guid = "1234567890abcdef1234567890abcdef";
        var scene = new SceneDocument();
        var node = scene.AddNode("node", "Triangle");
        node.MeshId = scene.AddMesh("tri", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddExternalMaterial("linked", guid, -1234, 3).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var link = copy.Materials["linked"].External;
        Assert.Equal(guid, link.Guid);
        Assert.Equal(-1234L, link.FileId);
        Assert.Equal(3, link.Type);
        var files = Unilacrum.Yaml.SceneYaml.Export(copy, "Triangle.prefab");
        Assert.Equal(2, files.Count);
        Assert.Contains("{fileID: -1234, guid: " + guid + ", type: 3}", files[0].Content.Source);
        Assert.Throws<InvalidDataException>(() => scene.AddExternalMaterial("bad", guid, 0));
        Assert.Throws<InvalidDataException>(() => scene.AddExternalMaterial("bad", "invalid", 1));
    }

    [Fact]
    public void SharedTriangleAndColorSurviveExchange()
    {
        var scene = new SceneDocument();
        var mesh = scene.AddMesh("tri", Points, [0, 1, 2]);
        var mat = scene.AddMaterial("orange", new Vector3(1, .5f, 0));
        foreach (var id in new[] { "a", "b" })
        {
            var node = scene.AddNode(id, id);
            node.MeshId = mesh.Id;
            node.MaterialId = mat.Id;
        }
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        Assert.Single(copy.Meshes);
        Assert.Single(copy.Materials);
        Assert.Equal(2, copy.Nodes.Count);
        foreach (var node in copy.Nodes)
        {
            var restored = copy.Meshes[node.MeshId];
            Assert.Equal(Points, restored.Vertices);
            Assert.Equal(new[] { 0, 1, 2 }, restored.Triangles);
            Assert.Equal(new[] { 3 }, restored.SubMeshIndexCounts);
            Assert.Equal(new[] { mat.Id }, node.MaterialIds);
            Assert.Empty(restored.Normals);
            Assert.Empty(restored.Tangents);
            Assert.Empty(restored.Colors);
            Assert.Empty(restored.UV0);
            Assert.Equal(mat.BaseColor, copy.Materials[node.MaterialId].BaseColor);
        }
    }

    [Fact]
    public void VertexAttributesSurviveExchange()
    {
        var scene = new SceneDocument();
        Vector3[] normals = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
        Vector4[] tangents = [new(0, 1, 0, -1), new(0, 0, 1, 1), new(1, 0, 0, -1)];
        Vector4[] colors = [new(1, 0, 0, 1), new(0, 1, 0, .5f), new(0, 0, 1, 0)];
        Vector2[] uv0 = [new(.25f, -.5f), new(1, 0), new(0, 2)];
        scene.AddMesh("all", Points, [0, 1, 2], normals, tangents, colors, uv0);
        scene.AddMesh("uv", Points, [0, 1, 2], null, uv0: uv0);

        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 7);
        var all = copy.Meshes["all"];
        Assert.Equal(normals, all.Normals);
        Assert.Equal(tangents, all.Tangents);
        Assert.Equal(colors, all.Colors);
        Assert.Equal(uv0, all.UV0);
        var uv = copy.Meshes["uv"];
        Assert.Empty(uv.Normals);
        Assert.Empty(uv.Tangents);
        Assert.Empty(uv.Colors);
        Assert.Equal(uv0, uv.UV0);
    }

    [Fact]
    public void SubMeshesMaterialsAndSparseUVsSurviveExchange()
    {
        var scene = new SceneDocument();
        int[] triangles = [0, 1, 2, 2, 1, 0];
        int[] counts = [3, 0, 3];
        Vector2[] uv1 = [new(1, .1f), new(1, .2f), new(1, .3f)];
        Vector2[] uv7 = [new(7, .1f), new(7, .2f), new(7, .3f)];
        scene.AddMesh("mesh", Points, triangles, null, null, null, null, counts,
            new Dictionary<int, IReadOnlyList<Vector2>> { [7] = uv7, [1] = uv1 });
        scene.AddMaterial("red", Vector3.UnitX);
        scene.AddMaterial("blue", Vector3.UnitZ);
        var node = scene.AddNode("a", "A");
        node.MeshId = "mesh";
        node.SetMaterials(["red", "blue", "red"]);

        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 8);
        var mesh = copy.Meshes["mesh"];
        var restored = Assert.Single(copy.Nodes);
        Assert.Equal(triangles, mesh.Triangles);
        Assert.Equal(counts, mesh.SubMeshIndexCounts);
        Assert.Empty(mesh.UV0);
        Assert.Equal(uv1, mesh.GetUVs(1));
        Assert.Empty(mesh.GetUVs(2));
        Assert.Equal(uv7, mesh.GetUVs(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => mesh.GetUVs(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => mesh.GetUVs(8));
        Assert.Equal("red", restored.MaterialId);
        Assert.Equal(new[] { "red", "blue", "red" }, restored.MaterialIds);
        restored.MaterialId = "blue";
        Assert.Equal(new[] { "blue" }, restored.MaterialIds);
        restored.SetMaterials([]);
        Assert.Empty(restored.MaterialIds);
    }

    [Fact]
    public void InvalidSubMeshCountsAndAdditionalUVsAreRejected()
    {
        var scene = new SceneDocument();
        int[] triangles = [0, 1, 2];
        foreach (int[] counts in new[] { new[] { -3, 6 }, new[] { 2, 1 }, new[] { 0 }, new[] { 6 } })
            Assert.Throws<InvalidDataException>(() =>
                scene.AddMesh("m", Points, triangles, null, null, null, null, counts, null));
        foreach (int channel in new[] { 0, 8 })
            Assert.Throws<InvalidDataException>(() =>
                scene.AddMesh("m", Points, triangles, null, null, null, null, null,
                    new Dictionary<int, IReadOnlyList<Vector2>> { [channel] = [Vector2.Zero] }));
        foreach (Vector2[] uvs in new[] { new[] { Vector2.Zero },
            new[] { Vector2.Zero, new Vector2(0, float.NaN), Vector2.Zero } })
            Assert.Throws<InvalidDataException>(() =>
                scene.AddMesh("m", Points, triangles, null, null, null, null, null,
                    new Dictionary<int, IReadOnlyList<Vector2>> { [1] = uvs }));
        Assert.Empty(scene.Meshes);
    }

    [Fact]
    public void EachEmbeddedSubMeshRequiresOneResolvedMaterial()
    {
        var scene = new SceneDocument();
        scene.AddMesh("mesh", Points, [0, 1, 2, 2, 1, 0], null, null, null, null, [3, 3], null);
        scene.AddMaterial("red", Vector3.UnitX);
        var node = scene.AddNode("a", "A");
        node.MeshId = "mesh";
        node.MaterialId = "red";
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetMaterials(["red", "red", "red"]);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetMaterials(["red", "missing"]);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetMaterials(["red", "red"]);
        Assert.Single(scene.Validate());
    }

    private static SceneDocument ReadPackage(MemoryStream bytes, byte minor)
    {
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
        using (var manifest = archive.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, minor }, prefix);
        }
        bytes.Position = 0;
        return ScenePackage.Read(bytes);
    }

    [Fact]
    public void VertexAttributesRequireFiniteValuesAndOneEntryPerVertex()
    {
        var scene = new SceneDocument();
        int[] triangles = [0, 1, 2];
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, [Vector3.UnitZ]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null, [Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null, colors: [Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null, uv0: [Vector2.Zero]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles,
            [Vector3.UnitZ, new Vector3(float.PositiveInfinity), Vector3.UnitZ]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null,
            [Vector4.One, new Vector4(1, 0, 0, float.NaN), Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null,
            colors: [Vector4.One, new Vector4(1, 1, 1, float.NegativeInfinity), Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null,
            uv0: [Vector2.Zero, new Vector2(0, float.NaN), Vector2.Zero]));
        Assert.Empty(scene.Meshes);
    }

    [Theory]
    [InlineData(SceneEmissionMode.Disabled)]
    [InlineData(SceneEmissionMode.Realtime)]
    [InlineData(SceneEmissionMode.Baked)]
    public void SharedEmissionMapPreservesExplicitMode(SceneEmissionMode mode)
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Mapped");
        node.MeshId = scene.AddMesh("mesh", Points, [0, 1, 2]).Id;
        var diffuse = new SceneTextureBinding("grid", "DiffuseColor", "Grid.png", "UVMap", Matrix3x2.Identity);
        var emission = new SceneTextureBinding("grid", "EmissiveColor", "Grid.png", "UVMap", Matrix3x2.Identity);
        scene.AddTexture("grid", "Grid", 1, 1, new byte[4]);
        node.MaterialId = scene.AddHdrMaterial("mapped", Vector3.One, Vector4.One, mode, [diffuse, emission]).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 41);
        var mapped = copy.Materials["mapped"];
        Assert.Equal(mode, mapped.EmissionMode);
        Assert.Equal(mode != SceneEmissionMode.Disabled, mapped.EmitsLight);
        var target = Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64;
        Assert.Single(new Unilacrum.AssetBundle.PrefabPlan(copy, target).Textures);
        Assert.Throws<InvalidDataException>(() =>
            scene.AddHdrMaterial("invalid", Vector3.One, Vector4.One, (SceneEmissionMode)99));
        scene.AddMaterial("duplicate", Vector3.One, [emission, emission]);
        Assert.Throws<NotSupportedException>(() => new Unilacrum.AssetBundle.PrefabPlan(scene, target));
    }

    [Fact]
    public void StandardSmoothnessKeepsZeroAndAboveOneDistinctFromUnset()
    {
        var scene = new SceneDocument();
        scene.AddMaterial("plain", Vector3.One);
        scene.AddStandardMaterial("rough", Vector3.One, 0);
        scene.AddStandardMaterial("polished", Vector3.One, 1.6f, opacity: .8f, emissionColor: Vector4.One);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 42);
        Assert.Null(copy.Materials["plain"].Smoothness);
        Assert.Equal(0f, copy.Materials["rough"].Smoothness);
        Assert.Equal(1.6f, copy.Materials["polished"].Smoothness);
        Assert.Equal(.8f, copy.Materials["polished"].Opacity);
        Assert.True(copy.Materials["polished"].EmitsLight);
        foreach (float invalid in new[] { -1f, float.PositiveInfinity, float.NaN })
            Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, invalid));
        var opaque = new SceneDocument();
        opaque.AddStandardMaterial("smooth", Vector3.One, .5f);
        Assert.Throws<NotSupportedException>(() => Unilacrum.Yaml.SceneYaml.Export(opaque, "Smooth.prefab"));
    }

    [Fact]
    public void EmissionPreservesHdrAlphaIndependentlyOfOpacity()
    {
        var scene = new SceneDocument();
        var rgba = new Vector4(2.4f, .75f, .3f, 3);
        scene.AddHdrMaterial("glow", Vector3.One, rgba, opacity: .8f);
        scene.AddHdrMaterial("off", Vector3.One, Vector4.Zero);
        scene.AddMaterial("plain", Vector3.One);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 40);
        var glow = copy.Materials["glow"];
        Assert.Equal(rgba, glow.EmissionColor);
        Assert.True(glow.EmitsLight);
        Assert.Equal(.8f, glow.Opacity);
        Assert.Equal(Vector4.Zero, copy.Materials["off"].EmissionColor);
        Assert.False(copy.Materials["off"].EmitsLight);
        Assert.Null(copy.Materials["plain"].EmissionColor);
        foreach (float invalid in new[] { -1f, float.PositiveInfinity, float.NaN })
            Assert.Throws<InvalidDataException>(() => scene.AddHdrMaterial("bad", Vector3.One, new Vector4(1, 1, 1, invalid)));
        var opaque = new SceneDocument();
        opaque.AddHdrMaterial("glow", Vector3.One, rgba);
        Assert.Throws<NotSupportedException>(() => Unilacrum.Yaml.SceneYaml.Export(opaque, "Glow.prefab"));
    }

    [Fact]
    public void HdrColorOnlyRequiresNewMinorWhenAChannelExceedsOne()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Triangle");
        node.MeshId = scene.AddMesh("mesh", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddHdrMaterial("white", Vector3.One).Id;
        using var ordinary = new MemoryStream();
        ScenePackage.Write(ordinary, scene);
        ReadPackage(ordinary, 1);
        var color = new Vector3(2, .25f, 1.125f);
        node.MaterialId = scene.AddHdrMaterial("bright", color, opacity: .5f).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 39);
        Assert.Equal(color, copy.Materials["bright"].BaseColor);
        Assert.Equal(.5f, copy.Materials["bright"].Opacity);
        foreach (float invalid in new[] { -1f, float.PositiveInfinity, float.NegativeInfinity, float.NaN })
            Assert.Throws<InvalidDataException>(() => copy.AddHdrMaterial("bad", new Vector3(invalid, 1, 1)));
        Assert.Throws<InvalidDataException>(() => copy.AddHdrMaterial("bad", color, opacity: 2));
        Assert.Throws<InvalidDataException>(() => copy.AddMaterial("bad", color));
        Assert.False(copy.Materials.ContainsKey("bad"));

        // Before 1.39 the same payload was invalid. Keep rejecting it even
        // when a package contains valid mesh and material references.
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Update, leaveOpen: true))
        using (var manifest = archive.GetEntry("manifest.pb")!.Open())
        {
            manifest.Position = 3;
            manifest.WriteByte(38);
        }
        bytes.Position = 0;
        Assert.Throws<InvalidDataException>(() => ScenePackage.Read(bytes));
    }

    [Fact]
    public void InvalidDataCannotBeRegistered()
    {
        var scene = new SceneDocument();
        foreach (var indices in new[] { new[] { 0, 1 }, new[] { 0, -1, 2 }, new[] { 0, 1, 3 } })
            Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, indices));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m",
            [Vector3.Zero, Vector3.One, new Vector3(float.NaN)], [0, 1, 2]));
        Assert.Throws<InvalidDataException>(() => scene.AddMaterial("c", new Vector3(float.NaN)));
        Assert.Throws<InvalidDataException>(() => scene.AddMaterial("c", new Vector3(2)));
        Assert.Empty(scene.Meshes);
        Assert.Empty(scene.Materials);
        scene.AddMesh("m", Points, [0, 1, 2]);
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, [0, 2, 1]));
    }

    [Fact]
    public void ReferencesMustResolveBeforeWriting()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("a", "A");
        node.MeshId = "missing";
        using var bytes = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => ScenePackage.Write(bytes, scene));
        node.MeshId = scene.AddMesh("tri", Points, [0, 1, 2]).Id;
        Assert.Throws<InvalidDataException>(() => ScenePackage.Write(bytes, scene));
        Assert.Equal(0, bytes.Length);
    }
}
