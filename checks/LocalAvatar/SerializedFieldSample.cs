using System;
using System.IO;
using System.Linq;
using Unilacrum;
using Unilacrum.Editor;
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
            if (snapshot["m_Name"].GetValue<string>() != source.name ||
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
}
