// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;
using Xunit;
using static Unilacrum.ComponentValue;

public sealed partial class AvatarPrefabTests
{
    const string DynamicsGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    const string AvatarsGuid = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string ControllerGuid = "cccccccccccccccccccccccccccccccc";
    const string ClipGuid = "dddddddddddddddddddddddddddddddd";
    const string ExpressionsGuid = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";

    void Dependency(string name, string guid, string content = null)
    {
        string path = Path.Combine(assets, name);
        File.WriteAllText(path + ".meta", "guid: " + guid);
        if (content != null) File.WriteAllText(path, content);
    }

    string PlaybackFixture(Action<SceneNode, SceneNode> configure)
    {
        // Only .meta files exist for the scripts.
        Dependency("VRC.SDK3.Dynamics.PhysBone.dll", DynamicsGuid);
        Dependency("VRCSDK3A.dll", AvatarsGuid);
        return Fixture(2, configure: configure);
    }

    static void Descriptor(SceneNode node, params (string Key, ComponentValue Value)[] fields) =>
        node.AddComponent(114, 6, "MonoBehaviour", [
            ("m_Script", Reference(542108242, AvatarsGuid)), ("VisemeSkinnedMesh", Reference(5)), .. fields]);

    SceneDocument Project(string input)
    {
        var avatar = AvatarPrefab.Import(assets, input, this, includePlayback: true);
        Assert.Equal(0, avatar.OmittedScripts);
        using var package = new MemoryStream();
        ScenePackage.Write(package, avatar.Scene);
        package.Position = 0;
        var scene = ScenePackage.Read(package);
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "playback.prefab.unity3d", BundleTarget.StandaloneWindows64,
            BundleCompression.None, new AvatarProfile(new("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAvatarDescriptor"),
                new("Test.dll", "Test", "Pipeline"), Vector3.Zero));
        Assert.NotEqual(0, output.Length);
        return scene;
    }

    [Fact]
    public void NetworkOwnerOrderUsesEditorWordOrderingAndStableTies()
    {
        string[] paths = ["Z", "a", "b", "C", "a1", "a2", "a10", "a_", "a/arm", "a/Arm", "!", "x",
            "X", "z-stuff", "Z/root", "あ", "う", "い", "a", "A", "a/arm", "a-", "a.", "aX", "a!", "a 2", "a 10", "a/0"];
        int[] expected = [10, 1, 18, 19, 21, 26, 25, 24, 22, 27, 8, 20, 9, 7, 4, 6, 5, 23, 2, 3, 11, 12, 0, 14, 13, 15, 17, 16];
        Assert.Equal(expected, AvatarPlayback.OrderNetworkOwners(Enumerable.Range(0, paths.Length), index => paths[index]));
    }

    [Fact]
    public void PhysBonesRetainInstanceReferencesSettingsAndNetworkOwners()
    {
        var path = PlaybackFixture((root, child) =>
        {
            Descriptor(root, ("networkIDs", Sequence(Mapping(("gameObject", Reference(3)), ("ID", Text("10")),
                ("SerializedTypeNames", Sequence())))));
            root.AddComponent(114, 11, "MonoBehaviour", ("m_Script", Reference(1661641543, DynamicsGuid)),
                ("rootTransform", Reference(4)), ("ignoreTransforms", Sequence(Reference(2))),
                ("colliders", Sequence(Reference(13), Reference(12))),
                ("pullCurve", Mapping(("m_Curve", Sequence(Mapping(("time", Text("0")), ("value", Text("0.75")),
                    ("outSlope", Text(".inf"))))))));
            child.AddComponent(114, 12, "MonoBehaviour", ("m_Script", Reference(-1631200402, DynamicsGuid)),
                ("m_Enabled", Text("0")), ("globalIgnoredPhysBones", Sequence(Reference(11))));
            child.AddComponent(114, 13, "MonoBehaviour", ("m_Script", Reference(-1631200402, DynamicsGuid)),
                ("radius", Text("0.125")));
            child.AddComponent(114, 14, "MonoBehaviour", ("m_Script", Reference(1661641543, DynamicsGuid)),
                ("ignoreOtherPhysBones", Text("1")));
            child.AddComponent(114, 15, "MonoBehaviour", ("m_Script", Reference(1661641543, DynamicsGuid)));
        });
        var scene = Project(path);
        var root = scene.Roots.Single();
        var face = scene.Nodes.Single(n => n.Name == "Face");
        var bone = root.Snapshots.Values.Single(s => s.TypeName == "VRCPhysBone");
        Assert.Equal(face.Id, bone["rootTransform"].Value);
        Assert.Equal(root.Id, Assert.Single(bone["ignoreTransforms"].Children).Value);
        Assert.False(bone["ignoreOtherPhysBones"].GetValue<bool>());
        Assert.Single(face.Snapshots.Values, s => s.TypeName == "VRCPhysBone" && s["ignoreOtherPhysBones"].GetValue<bool>());
        Assert.Equal(float.PositiveInfinity, Assert.Single(bone["pullCurve"]["m_Curve"].Children)["outSlope"].Value);
        var linked = bone["colliders"].Children.Select(c => face.Snapshots[c.GetValue<string>()]).ToArray();
        Assert.Equal(.125f, linked[0]["radius"].Value);
        Assert.Equal(false, linked[1]["m_Enabled"].Value);
        Assert.Equal(bone.Key, Assert.Single(linked[1]["globalIgnoredPhysBones"].Children).Value);
        Assert.Equal(true, linked[0]["globalCollisionAllowSelf"].Value);
        var ids = root.Snapshots["AvatarDescriptor"]["networkIDs"].Children;
        Assert.Equal(2, ids.Count);
        Assert.Equal(10L, ids.Single(id => id["gameObject"].GetValue<string>() == face.Id)["ID"].Value);
        Assert.Equal(11L, ids.Single(id => id["gameObject"].GetValue<string>() == root.Id)["ID"].Value);
    }

    [Fact]
    public void RefusesTransformInPlaceOfAComponentInstance()
    {
        var path = PlaybackFixture((root, _) =>
        {
            Descriptor(root);
            root.AddComponent(114, 11, "MonoBehaviour", ("m_Script", Reference(1661641543, DynamicsGuid)),
                ("colliders", Sequence(Reference(4))));
        });
        var error = Assert.Throws<InvalidDataException>(() => AvatarPrefab.Import(assets, path, this, includePlayback: true));
        Assert.Contains("VRCPhysBoneColliderBase", error.Message);
    }

    [Fact]
    public void NonModelDependenciesNeverReachTheFbxBackend()
    {
        Dependency("NotAModel.asset", ExpressionsGuid, "");
        var path = PlaybackFixture((root, _) =>
        {
            Descriptor(root);
            root.AddComponent(95, 7, "Animator", ("m_Avatar", Reference(9000000, ExpressionsGuid)));
        });
        var error = Assert.Throws<NotSupportedException>(() => AvatarPrefab.Import(assets, path, this, includePlayback: true));
        Assert.Contains("FBX", error.Message);
        Assert.Equal(0, modelImports);
    }

    [Fact]
    public void ResolvesCyclicSubmenusAndLegacyParameterDefaults()
    {
        Dependency("Options.asset", ExpressionsGuid, $$"""
            --- !u!114 &1
            MonoBehaviour:
              m_Script: {fileID: -340790334, guid: {{AvatarsGuid}}, type: 3}
              m_Name: Top
              controls:
              - name: Switch
                subMenu: {fileID: 2}
            --- !u!114 &2
            MonoBehaviour:
              m_Script: {fileID: -340790334, guid: {{AvatarsGuid}}, type: 3}
              m_Name: Child
              controls:
              - name: Return
                subMenu: {fileID: 1, guid: {{ExpressionsGuid}}, type: 2}
            --- !u!114 &3
            MonoBehaviour:
              m_Script: {fileID: -1506855854, guid: {{AvatarsGuid}}, type: 3}
              parameters:
              - name: Show
                valueType: 2
                saved: 0
            """);
        string path = PlaybackFixture((root, _) => Descriptor(root,
            ("customExpressions", Text("1")), ("expressionsMenu", Reference(1, ExpressionsGuid)),
            ("expressionParameters", Reference(3, ExpressionsGuid))));
        var data = Project(path).Roots.Single().Snapshots;
        var descriptor = data["AvatarDescriptor"];
        var menu = data[descriptor["expressionsMenu"].GetValue<string>()];
        ObjectSnapshot Sub(ObjectSnapshot m) => data[Assert.Single(m["controls"].Children)["subMenu"].GetValue<string>()];
        Assert.Equal(menu.Key, Sub(Sub(menu)).Key);
        Assert.Equal(2, data.Values.Count(s => s.TypeName == "VRCExpressionsMenu"));
        var parameter = Assert.Single(data[descriptor["expressionParameters"].GetValue<string>()]["parameters"].Children);
        Assert.Equal(false, parameter["saved"].Value);
        Assert.Equal(true, parameter["networkSynced"].Value);
        Assert.Equal(8UL, parameter["bitWidth"].Value);
    }

    string ControllerFixture(string motion, string extra = "")
    {
        Dependency("Test.controller", ControllerGuid, $$"""
            --- !u!91 &1
            AnimatorController:
              m_Name: Example
              m_AnimatorParameters:
              - m_Name: Mode
                m_Type: 3
                m_DefaultInt: 1
              m_AnimatorLayers:
              - m_Name: Base
                m_StateMachine: {fileID: 2}
                m_SyncedLayerIndex: -1
            --- !u!1107 &2
            AnimatorStateMachine:
              m_DefaultState: {fileID: 3}
              m_ChildStates:
              - m_State: {fileID: 3}
              - m_State: {fileID: 4}
              m_StateMachineTransitions: {}
            --- !u!1102 &3
            AnimatorState:
              m_Name: Wait
              m_Transitions: [{fileID: 5}, {fileID: 6}]
              m_Motion: {{motion}}
            --- !u!1102 &4
            AnimatorState:
              m_Name: Play
              m_Motion: {{motion}}
            --- !u!1101 &5
            AnimatorStateTransition:
              m_DstState: {fileID: 4}
              m_Conditions:
              - m_ConditionMode: 6
                m_ConditionEvent: Mode
                m_EventTreshold: 2
            --- !u!1101 &6
            AnimatorStateTransition:
              m_Mute: 1
              m_DstState: {fileID: 3}
            --- !u!1102 &7
            AnimatorState:
              m_Name: Orphan
              m_Motion: {fileID: 7400000, guid: 00000000000000000000000000000000, type: 2}
            {{extra}}
            """);
        return PlaybackFixture((root, face) =>
        {
            Descriptor(root);
            root.AddComponent(95, 7, "Animator", ("m_Enabled", Text("1")), ("m_Avatar", Reference(0)),
                ("m_UpdateMode", Text("2")), ("m_Controller", Reference(1, ControllerGuid)));
            face.AddComponent(114, 9, "MonoBehaviour", ("m_Script", Reference(1661641543, DynamicsGuid)));
        });
    }

    [Fact]
    public void AnimatorReusesReachableClipsAndBindsMusclesWithoutCachedBindings()
    {
        Dependency("Hold.anim", ClipGuid, $$"""
            --- !u!74 &7400000
            AnimationClip:
              m_Name: Hold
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
              - classID: 95
                attribute: LeftHand.Thumb.1 Stretched
                path:
                curve:
                  m_Curve:
                  - {time: 0, value: 0.125, outSlope: 0.5}
                  - {time: 1, value: 0.625, inSlope: 0.5}
              - classID: 95
                attribute: RightHandTDOF.z
                path:
                curve:
                  m_Curve:
                  - {time: 0, value: 0}
              - classID: 114
                attribute: m_Enabled
                script: {fileID: 1661641543, guid: {{DynamicsGuid}}, type: 3}
                path: Face
                curve:
                  m_Curve:
                  - {time: 0, value: 0}
              - classID: 137
                attribute: blendShape.Smile
                path: Face
                curve:
                  m_Curve:
                  - {time: 0, value: 25}
              - classID: 23
                attribute: material._Color.r
                path: Face
                curve:
                  m_Curve:
                  - {time: 0, value: 1}
              - classID: 198
                attribute: EmissionModule.rateOverTime.scalar
                path: Effects
                curve:
                  m_Curve:
                  - {time: 0, value: 2}
              m_ClipBindingConstant:
                genericBindings: []
            """);
        var data = Project(ControllerFixture($"{{fileID: 7400000, guid: {ClipGuid}, type: 2}}")).Roots.Single().Snapshots;
        Assert.Equal(2L, data["Animator.settings"]["m_UpdateMode"].Value);
        var controller = data[data["AvatarPlayback"]["controller"].GetValue<string>()];
        var clip = Assert.Single(data.Values, s => s.TypeName == "AnimationClip");
        var table = controller["clips"].Children;
        Assert.Equal(2, table.Count);
        Assert.All(table, f => Assert.Equal(clip.Key, f.Value));
        var states = Assert.Single(controller["layers"].Children)["states"].Children;
        Assert.Equal(2, states.Count);
        Assert.All(states, s => Assert.Equal(true, s["loop"].Value));
        var transition = Assert.Single(states[0]["transitions"].Children);
        Assert.Equal(1L, transition["target"].Value);
        Assert.Equal(2f, Assert.Single(transition["conditions"].Children)["threshold"].Value);
        var curves = clip["curves"].Children;
        Assert.Equal(97L, curves[0]["target"]["attribute"].Value);
        Assert.Equal(-.5f, curves[0]["muscle"]["delta"].Value);
        Assert.Equal(199L, curves[1]["target"]["attribute"].Value);
        Assert.Equal(24L, curves[2]["target"]["custom"].Value);
        Assert.Equal(-989082031L, curves[2]["target"]["attribute"].Value);
        Assert.Equal("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone", curves[2]["target"]["script"].Value);
        Assert.Equal(20L, curves[3]["target"]["custom"].Value);
        Assert.Equal(22L, curves[4]["target"]["custom"].Value);
        Assert.Equal(0x4daf8b71L, curves[4]["target"]["attribute"].Value);
        Assert.Equal(27L, curves[5]["target"]["custom"].Value);
        Assert.Equal((long)unchecked((int)0xabdf1c6f), curves[5]["target"]["attribute"].Value);
    }

    [Theory]
    [InlineData(137, "material._Color.a", 22, 0x7daf8b71u)]
    [InlineData(25, "material._Color.x", 22, 0x0daf8b71u)]
    [InlineData(199, "material._Color", 22, 0x8daf8b71u)]
    [InlineData(23, "material._MainTex_ST.x", 22, 0x0686c589u)]
    [InlineData(198, "InitialModule.startColor.maxColor.g", 27, 0x9ec348d4u)]
    [InlineData(198, "EmissionModule.enabled", 27, 0x40ca81b5u)]
    [InlineData(137, "m_SortingOrder", 26, 3762991556u)]
    [InlineData(23, "m_ReceiveShadows", 26, 2539813375u)]
    [InlineData(137, "m_Enabled", 0, 3305885265u)]
    [InlineData(1818360608, "m_Sources.Array.data[16].weight", 31, 268u)]
    [InlineData(1818360609, "m_Sources.Array.data[2].weight", 32, 44u)]
    [InlineData(1818360610, "m_Sources.Array.data[2].weight", 33, 44u)]
    [InlineData(895512359, "m_Sources.Array.data[2].weight", 34, 39u)]
    [InlineData(1773428102, "m_Sources.Array.data[2].weight", 35, 47u)]
    [InlineData(1183024399, "m_Sources.Array.data[2].weight", 36, 36u)]
    [InlineData(1773428102, "m_TranslationOffsets.Array.data[1].y", 35, 25u)]
    [InlineData(1773428102, "m_RotationOffsets.Array.data[1].z", 35, 29u)]
    [InlineData(1183024399, "m_Roll", 36, 0xfffffff5u)]
    [InlineData(1818360609, "m_Weight", 32, 0xfffffff3u)]
    [InlineData(1818360610, "m_ScaleAtRest.z", 33, 0xfffffff2u)]
    [InlineData(1818360608, "m_Enabled", 0, 3305885265u)]
    [InlineData(108, "m_Intensity", 25, 0x35929989u)]
    [InlineData(108, "m_Color.g", 25, 0xfb417dacu)]
    [InlineData(108, "m_Shadows.m_Bias", 25, 0x9e6afa38u)]
    [InlineData(108, "m_Enabled", 0, 0xc50bce51u)]
    [InlineData(108, "m_Type", 0, 0xb243c236u)]
    public void PlayerPropertyEncoding(int type, string name, int custom, uint attribute)
    {
        var target = AvatarPlayback.NumericTarget(type, name);
        Assert.Equal((long)custom, target["custom"].Value);
        Assert.Equal((long)unchecked((int)attribute), target["attribute"].Value);
    }

    [Theory]
    [InlineData(137, "material._MainTex.offset.x")]
    [InlineData(137, "material._Foo.xy")]
    [InlineData(137, "material._Foo.R")]
    [InlineData(23, "materials.Array.data[0]._Color.r")]
    [InlineData(198, "EmissionModule.unknown")]
    [InlineData(198, "InitialModule.enabled")]
    [InlineData(198, "EmissionModule.m_Bursts.Array.data[8].probability")]
    [InlineData(198, "startDelay.scalar")]
    [InlineData(199, "EmissionModule.enabled")]
    public void GenericFieldBindingForOtherPaths(int type, string name) =>
        Assert.Equal(0L, AvatarPlayback.NumericTarget(type, name)["custom"].Value);

    [Fact]
    public void RejectsCyclicBlendTrees()
    {
        string path = ControllerFixture("{fileID: 8}", """
            --- !u!206 &8
            BlendTree:
              m_Childs:
              - m_Motion: {fileID: 8}
                m_Position: {x: 0, y: 0}
            """);
        var error = Assert.Throws<InvalidDataException>(() => AvatarPrefab.Import(assets, path, this, includePlayback: true));
        Assert.Contains("blend tree", error.Message);
    }
}
