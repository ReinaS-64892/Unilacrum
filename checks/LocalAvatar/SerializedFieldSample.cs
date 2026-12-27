// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unilacrum;
using Unilacrum.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public abstract class SerializedFieldBase : ScriptableObject
{
    [SerializeField, HideInInspector] private int m_Inherited = 73;
    public int Inherited => m_Inherited;
}

// Exercise Unity's actual serialization decisions, including a private field
// with an Inspector-hidden parent and private fields inside an array.
public sealed class SerializedFieldSample : SerializedFieldBase
{
    [Serializable]
    sealed class Entry
    {
        [SerializeField] private string label;
        public Entry(string value) => label = value;
        public string Label => label;
    }

    [SerializeField, HideInInspector] private Entry[] entries = { new Entry("one"), new Entry("two") };
    [SerializeField] private int[] empty = Array.Empty<int>();
    [SerializeField] private Transform target;
    [field: SerializeField] public int Setting { get; private set; } = 42;
    [NonSerialized] public int excluded = 12;
    private int transient = 34;
    public int visible = 56;

    public static void Verify()
    {
        var source = CreateInstance<SerializedFieldSample>();
        var go = new GameObject("Target");
        try
        {
            source.name = "Sample asset";
            source.target = go.transform;
            var doc = new SceneDocument();
            var owner = doc.AddNode("owner", "Test");
            var node = doc.AddNode("target", "Target", owner.Id);
            owner.AddSnapshot(SerializedObjectCapture.CaptureScript(source, "script",
                value => value == source.target ? node.Id : null));
            using var stream = new MemoryStream();
            ScenePackage.Write(stream, doc);
            stream.Position = 0;
            var snapshot = ScenePackage.Read(stream).Roots.Single().Snapshots["script"];
            if (snapshot.MonoScriptAssemblyName != source.GetType().Assembly.GetName().Name ||
                snapshot["m_Name"].GetValue<string>() != source.name ||
                snapshot["m_Inherited"].GetValue<long>() != source.Inherited ||
                snapshot["<Setting>k__BackingField"].GetValue<long>() != source.Setting ||
                snapshot["visible"].GetValue<long>() != source.visible ||
                !snapshot["entries"].Children.Select(e => e["label"].GetValue<string>())
                    .SequenceEqual(source.entries.Select(e => e.Label)) ||
                snapshot["empty"].ElementType != "int" || snapshot["empty"].Children.Count != source.empty.Length ||
                !snapshot["target"].IsReference || snapshot["target"].GetValue<string>() != node.Id ||
                snapshot.Fields.Any(f => f.Name is nameof(excluded) or nameof(transient) or "m_Script"))
                throw new InvalidDataException("Unexpected serialized field coverage.");
            Debug.Log("ULAC_PRIVATE_FIELDS_OK");
        }
        finally
        {
            DestroyImmediate(go);
            DestroyImmediate(source);
        }
    }

    // A missing default-valued field may appear unchanged when the Editor
    // loads an old layout. Compare the actual .ulac declarations separately.
    public static void VerifyAvatar()
    {
        Verify();
        using var file = File.OpenRead("built.ulac");
        var doc = ScenePackage.Read(file, ScenePackage.AvatarSceneLimit);
        var snapshots = doc.Nodes.SelectMany(n => n.Snapshots.Values).ToArray();
        var scene = EditorSceneManager.OpenScene(HumanoidSample.ScenePath);
        var scripts = scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<MonoBehaviour>(true));
        int count = 0, fields = 0;
        foreach (var group in scripts.GroupBy(script => script.GetType()))
        {
            var expected = new List<(string, string)>();
            var sample = group.First();
            using var properties = new SerializedObject(sample);
            using var p = properties.GetIterator();
            for (bool first = true; p.Next(first); first = false)
            {
                if (p.name is "m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or
                    "m_PrefabAsset" or "m_GameObject" or "m_EditorHideFlags" or "m_Script" or "m_Name" or
                    "m_EditorClassIdentifier") continue;
                expected.Add((p.name, p.type));
            }
            var actual = snapshots.Where(s => s.TypeName == group.Key.Name && s.TypeNamespace == group.Key.Namespace &&
                s.AssemblyName == group.Key.Assembly.GetName().Name + ".dll").ToArray();
            if (actual.Length != group.Count() ||
                actual.Any(s => !expected.SequenceEqual(s.Fields.Select(f => (f.Name, f.TypeName)))))
                throw new InvalidDataException("Different script fields in .ulac for " + group.Key.Name);
            count += actual.Length;
            fields += expected.Count * actual.Length;
        }
        if (count == 0 || doc.Roots.Single().Snapshots["AvatarDescriptor"]["animationHashSet"].Children.Count == 0)
            throw new InvalidDataException("Missing final script fields.");
        Debug.Log($"ULAC_SCRIPT_FIELDS_OK scripts={count} fields={fields}");

        // The Editor can synthesize defaults on load. Check the captured
        // metadata and the ordered references before invoking the writer.
        var saved = doc.Roots.Single().Snapshots;
        if (!saved["GameObject.components"]["m_Component"].Children.Take(4).Select(c => c.GetValue<string>())
            .SequenceEqual(new[] { "Transform", "PipelineManager", "Animator", "AvatarDescriptor" }))
            throw new InvalidDataException("Missing root component order.");
        var renderer = doc.Nodes.Single(n => n.Snapshots.ContainsKey("Renderer.settings"));
        var skin = renderer.Snapshots["SkinnedMeshRenderer.settings"];
        if (!skin["m_RootBone"].IsReference || skin["m_BlendShapeWeights"].Children.Single().GetValue<float>() != 25 ||
            !skin.Fields.Any(f => f.Name == "m_AABB") || !skin.Fields.Any(f => f.Name == "m_DirtyAABB"))
            throw new InvalidDataException("Missing captured skinned renderer settings.");
        var mesh = saved["AvatarMesh." + renderer.MeshId];
        var image = saved["AvatarTexture." + doc.Textures.Single().Key];
        if (!image["m_IsReadable"].GetValue<bool>() || image["m_WrapW"].GetValue<long>() != (int)TextureWrapMode.Mirror ||
            !image.Fields.Any(f => f.Name == "m_IgnoreMipmapLimit"))
            throw new InvalidDataException("Missing captured texture settings.");
        var shape = mesh["shapes"].Children.Single();
        var material = saved[(HumanoidSample.UseLayers ? "AvatarMaterial." : "AvatarMaterialSettings.") + "mat0"];
        if (!saved["Animator.settings"]["m_KeepAnimatorStateOnDisable"].GetValue<bool>() ||
            renderer.Snapshots["Renderer.settings"]["m_SortingOrder"].GetValue<long>() != -7 ||
            mesh["streams"].GetValue<ReadOnlyMemory<byte>>().Length != 14 ||
            mesh["dimensions"].GetValue<ReadOnlyMemory<byte>>().Span[13] != 4 ||
            !mesh.Fields.Any(f => f.Name == "stripUnusedMeshComponents" && f.TypeName == "bool") ||
            mesh["m_BonesAABB"].Children.Count != 1 || shape["hasNormals"].GetValue<bool>() || shape["hasTangents"].GetValue<bool>() ||
            material["name"].GetValue<string>() != "HumanoidTextured" || material["queue"].GetValue<long>() != -1 ||
            !material["m_DoubleSidedGI"].GetValue<bool>() || material["textureSlots"].Children.Count != 1)
            throw new InvalidDataException("Missing captured Animator, Renderer, Mesh or Material settings.");
        var clips = snapshots.Single(s => s.TypeName == "AnimatorController" &&
            s["name"].GetValue<string>() == "SampleBase")["clips"].Children;
        var stride = saved[clips[1].GetValue<string>()];
        var muscle = stride["curves"].Children.SelectMany(c => c.Children).Single(f => f.Name == "muscle");
        if (clips.Count != 12 || clips[1].GetValue<string>() != clips[11].GetValue<string>() ||
            stride["assetPath"].GetValue<string>() != "Assets/Stride1.anim" || muscle["index"].GetValue<long>() != 39 ||
            muscle["delta"].GetValue<float>() != .2f)
            throw new InvalidDataException("Missing controller clip references or muscle delta.");
        var axes = saved[clips[3].GetValue<string>()]["curves"].Children.Where(f =>
            f["property"].GetValue<string>().StartsWith("m_LocalPosition.", StringComparison.Ordinal));
        if (axes.Count() != 3 || axes.Any(f => f["keys"].GetValue<ReadOnlyMemory<byte>>().Length != 3 * 16))
            throw new InvalidDataException("Missing synchronized transform keys.");
        // Player-space result for the simultaneous rotation and translation
        // of Stride4. Check single-precision rounding, including the sign.
        var delta = saved[clips[4].GetValue<string>()]["motionSettings"]["m_RootX"];
        if (!delta.Children.Select(f => f.GetValue<float>()).SequenceEqual(new[] {
            -.22406337f, .039508253f, -.66199285f, -.107598014f, -.07627201f, .5056913f, .8525734f }))
            throw new InvalidDataException("Incorrect relative root transform.");
        var weighted = saved[clips[5].GetValue<string>()]["curves"].Children.Single(f =>
            f["property"].GetValue<string>() == HumanTrait.MuscleName[2])["keys"].GetValue<ReadOnlyMemory<byte>>();
        if (weighted.Length != 23 * 16 || BitConverter.ToSingle(weighted.Span) != .115f ||
            BitConverter.ToSingle(weighted.Span.Slice(16)) != 4f / 30 ||
            BitConverter.ToSingle(weighted.Span.Slice(22 * 16)) != .847f)
            throw new InvalidDataException("Incorrect weighted curve sample times.");
        var trimmed = saved[clips[6].GetValue<string>()];
        var spine = trimmed["curves"].Children.Single(f => f["property"].GetValue<string>() == "SpineTDOF.y");
        if (spine["target"]["attribute"].GetValue<long>() != 138 ||
            spine["range"]["start"].GetValue<float>() != .0625f || spine["range"]["stop"].GetValue<float>() != .1875f)
            throw new InvalidDataException("Missing trimmed translation curve endpoints.");
        // Halfway between the samples at 1/6 and 1/3 of the eased segment.
        var root = trimmed["motionSettings"];
        if (!trimmed["humanMotion"].GetValue<bool>() || trimmed["m_UseHighQualityCurve"].GetValue<bool>() ||
            !(Math.Abs(root["m_StartX"].Children[0].GetValue<float>() - 1f / 48) < 1e-7f) ||
            root["m_StopX"].Children[0].GetValue<float>() != .125f)
            throw new InvalidDataException("Incorrect sampled root motion.");
        var step = saved.Values.Single(s => s.TypeName == "AnimationClip" && s["name"].GetValue<string>() == "Stride7");
        var pose = step["motionSettings"];
        if (pose["m_StartX"].Children[1].GetValue<float>() != .5f ||
            pose["m_StopX"].Children[1].GetValue<float>() != .75f ||
            pose["m_LeftFootStartX"].Children[2].GetValue<float>() != .25f ||
            pose["m_GoalArray[0]"].Children[2].GetValue<float>() != .5f ||
            !step["curves"].Children.SelectMany(c => c.Children).Any(f => f.Name == "muscle" &&
                f["index"].GetValue<long>() == 55 && f["delta"].GetValue<float>() == -.25f))
            throw new InvalidDataException("Missing root, goal or finger motion.");
        if (HumanoidSample.UseLayers)
        {
            var shader = saved[saved["AvatarMaterial.mat1"]["shader"].GetValue<string>()];
            var passes = shader["passes"].Children;
            if (shader["m_AssetGUID"].Children.Count != 4 || shader["m_KeywordNames"].Children.Count != 7 ||
                shader["m_KeywordFlags"].Children.Count != 7 || passes[1]["Geometry"]["variants"].Children.Count != 3 ||
                passes[2]["usePass"]["m_UseName"].GetValue<string>() != "Unilacrum/AvatarDiffuse/BASE" ||
                passes[3]["Vertex"]["variants"].Children.Count != 6 || passes[3]["Fragment"]["variants"].Children.Count != 6)
                throw new InvalidDataException("Missing shader keywords, UsePass or stereo and shadow variants.");
            int Overrides(string stage, string field) => passes[3][stage]["variants"].Children.Count(
                variant => variant.Children.Any(item => item.Name == field && item.Children.Count > 0));
            if (Overrides("Vertex", "attributes") != 3 || Overrides("Vertex", "buffers") != 3 ||
                Overrides("Fragment", "textures") != 3)
                throw new InvalidDataException("Missing point-light shadow bindings.");
        }
        Debug.Log("ULAC_PLAYER_FIELDS_OK");
    }
}
