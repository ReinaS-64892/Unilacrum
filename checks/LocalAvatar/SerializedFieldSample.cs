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
            var owner = doc.CreateGameObject("Test");
            var node = owner.CreateChild("Target");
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
                if (sample is VRC.Core.PipelineManager && p.name == "blueprintId") continue;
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
    }
}
