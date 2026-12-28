// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;

public sealed partial class AvatarPrefabTests
{
    const string ModelGuid = "12345678901234567890123456789012";

    string ModelMotionFixture(string motion, string extra = "", bool savedId = true)
    {
        string path = ControllerFixture(motion, extra);
        static SceneTransformSample At(float y) => new(Vector3.UnitY * y, Quaternion.Identity, Vector3.One);
        modelAnimation = new SceneAnimation("Bounce", 0, 1, 2,
            [new TransformTrack("joint", [At(0), At(1), At(0)])], null, "Bounce", true);
        string table = savedId ? "[{first: {74: 7400000}, second: Bounce}]" : "[]";
        File.AppendAllText(Path.Combine(assets, "a.fbx.meta"), $"\nModelImporter:\n  internalIDToNameTable: {table}\n");
        return path;
    }

    [Theory]
    [InlineData(true, 7400000)]
    [InlineData(false, -2597794908530434257)]
    public void ResolvesModelMotionsWithTheGeometryImportAndWritesClipCurves(bool savedId, long fileId)
    {
        string path = ModelMotionFixture($"{{fileID: {fileId}, guid: {ModelGuid}, type: 3}}", savedId: savedId);
        var data = Project(path).Roots.Single().Snapshots;
        Assert.Equal(1, modelImports);
        var clip = Assert.Single(data.Values, x => x.TypeName == "AnimationClip");
        Assert.Equal("Assets/a.fbx", clip["assetPath"].Value);
        Assert.Equal("Bounce", clip["name"].Value);
        var curve = Assert.Single(clip["curves"].Children, c => c["property"].GetValue<string>() == "m_LocalPosition.y");
        Assert.Equal("Face", curve["path"].Value);
        var keys = curve["keys"].GetValue<ReadOnlyMemory<byte>>().Span;
        Assert.Equal(48, keys.Length);
        Assert.Equal(0f, BitConverter.ToSingle(keys[4..]));
        Assert.Equal(.5f, BitConverter.ToSingle(keys[16..]));
        Assert.Equal(1f, BitConverter.ToSingle(keys[20..]));
        Assert.Equal(0f, BitConverter.ToSingle(keys[36..]));
        var controller = data[data["AvatarPlayback"]["controller"].GetValue<string>()];
        Assert.Equal(2, controller["clips"].Children.Count);
        Assert.All(controller["clips"].Children, item => Assert.Equal(clip.Key, item.Value));
        Assert.All(Assert.Single(controller["layers"].Children)["states"].Children,
            state => Assert.True(state["loop"].GetValue<bool>()));
    }

    [Fact]
    public void BlendTreeChecksEachPointerEvenWhenTheClipWasAlreadyImported()
    {
        string path = ModelMotionFixture("{fileID: 8}", $$"""
            --- !u!206 &8
            BlendTree:
              m_BlendType: 0
              m_BlendParameter: Mode
              m_Childs:
              - m_Motion: {fileID: 7400000, guid: {{ModelGuid}}, type: 3}
                m_Position: {x: 0, y: 0}
              - m_Motion: {fileID: 7400000, guid: {{ModelGuid}}, type: 2}
                m_Position: {x: 1, y: 0}
            """);
        var unresolved = new List<UnresolvedMotion>();
        var avatar = AvatarPrefab.Import(assets, path, this, includePlayback: true, onUnresolvedMotion: unresolved.Add);
        Assert.Equal(new UnresolvedMotion(ControllerGuid, 8, ModelGuid, 7400000, 2,
            MotionReferenceError.ReferenceTypeMismatch), Assert.Single(unresolved));
        var data = avatar.Scene.Roots.Single().Snapshots;
        var controller = data[data["AvatarPlayback"]["controller"].GetValue<string>()];
        var clip = Assert.Single(data.Values, c => c.TypeName == "AnimationClip");
        Assert.All(Assert.Single(controller["layers"].Children)["states"].Children, state =>
        {
            var motions = state["motions"].Children;
            Assert.Equal(2, motions.Count);
            Assert.Equal(clip.Key, motions[1]["clip"].Value);
            Assert.Equal(-1L, motions[0]["children"].Children[1]["index"].Value);
        });
        // Re-reading from disk must still see the original invalid pointer.
        Assert.Throws<InvalidDataException>(() => AvatarPrefab.Import(assets, path, this, includePlayback: true));
    }

    [Theory]
    [InlineData(2, MotionReferenceError.MissingAsset)]
    [InlineData(3, MotionReferenceError.ReferenceTypeMismatch)]
    public void OnlyTheOptInPlaybackDiagnosticLeavesUnresolvedMotionsEmpty(int type, MotionReferenceError reason)
    {
        if (type == 3) Dependency("Standalone.anim", ClipGuid, "");
        var path = ControllerFixture($"{{fileID: 7400000, guid: {ClipGuid}, type: {type}}}");
        Assert.Throws<InvalidDataException>(() => AvatarPrefab.Import(assets, path, this, includePlayback: true));
        var unresolved = new List<UnresolvedMotion>();
        var avatar = AvatarPrefab.Import(assets, path, this, includePlayback: true, onUnresolvedMotion: unresolved.Add);
        Assert.Equal(new long[] { 3, 4 }, unresolved.Select(r => r.OwnerId));
        Assert.All(unresolved, r => Assert.Equal(
            new UnresolvedMotion(ControllerGuid, r.OwnerId, ClipGuid, 7400000, type, reason), r));
        var data = avatar.Scene.Roots.Single().Snapshots;
        var controller = data[data["AvatarPlayback"]["controller"].GetValue<string>()];
        Assert.Empty(controller["clips"].Children);
        Assert.All(Assert.Single(controller["layers"].Children)["states"].Children,
            state => Assert.Empty(state["motions"].Children));
    }

    [Fact]
    public void DoesNotRecoverAnUnknownModelSubassetAsAMissingFile()
    {
        string path = ModelMotionFixture($"{{fileID: 7400000, guid: {ModelGuid}, type: 3}}", savedId: false);
        var unresolved = new List<UnresolvedMotion>();
        var error = Assert.Throws<InvalidDataException>(() =>
            AvatarPrefab.Import(assets, path, this, includePlayback: true, onUnresolvedMotion: unresolved.Add));
        Assert.Contains("Missing animation clip", error.Message);
        Assert.Empty(unresolved);
    }
}
