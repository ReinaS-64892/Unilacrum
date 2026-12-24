using System.Linq;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class FbxProbe
{
    public static void Dump()
    {
        using var output = File.CreateText("observed.tsv");
        EditorSettings.serializationMode = SerializationMode.ForceText;
        GameObject Instance(string file) => (GameObject)PrefabUtility.InstantiatePrefab(
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + file));
        void Save(GameObject go, string name)
        {
            go.name = name;
            PrefabUtility.RecordPrefabInstancePropertyModifications(go);
            PrefabUtility.SaveAsPrefabAsset(go, "Assets/" + name + ".prefab");
            Object.DestroyImmediate(go);
        }
        var part = Instance("Binary.fbx");
        var tip = part.transform.Find("Arm/Tip");
        tip.localPosition = new Vector3(1, 2, 3);
        PrefabUtility.RecordPrefabInstancePropertyModifications(tip);
        Save(part, "Middle");
        var last = Instance("Middle.prefab");
        var arm = last.transform.Find("Arm");
        arm.localScale = new Vector3(2, 2, 2);
        PrefabUtility.RecordPrefabInstancePropertyModifications(arm);
        Save(last, "Final");
        var container = new GameObject("Container");
        Instance("Final.prefab").transform.SetParent(container.transform, false);
        var second = Instance("Final.prefab");
        second.transform.SetParent(container.transform, false);
        var renderer = second.GetComponentInChildren<MeshRenderer>();
        var material = new Material(renderer.sharedMaterial.shader) { color = Color.red };
        AssetDatabase.CreateAsset(material, "Assets/Override.mat");
        renderer.sharedMaterial = material;
        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        Save(container, "Container");
        foreach (var path in Directory.GetFiles("Assets", "*.fbx").Concat(Directory.GetFiles("Assets", "*.prefab")))
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!root) throw new InvalidDataException(path);
            void Record(Object obj, string address)
            {
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long id))
                    throw new InvalidDataException(path);
                output.WriteLine($"{path}\t{address}\t{obj.GetType().Name}\t{id}");
            }
            void Visit(Transform t, string address)
            {
                Record(t.gameObject, address);
                foreach (var c in t.GetComponents<Component>()) Record(c, address);
                foreach (Transform child in t) Visit(child, address + "/" + child.name);
            }
            Visit(root.transform, "");
            foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(path))
                if (obj is Mesh) Record(obj, obj.name);
        }
    }
    public static void VerifyCollider(GameObject model, bool expected)
    {
        var colliders = model.GetComponentsInChildren<Collider>(true);
        if (colliders.Length != (expected ? 1 : 0))
            throw new InvalidDataException($"Unexpected collider count for {model.name}.");
        if (!expected) return;
        var mesh = model.GetComponentInChildren<MeshFilter>(true);
        if (colliders[0] is not MeshCollider c || c.gameObject != mesh.gameObject ||
            !c.sharedMesh || c.sharedMesh != mesh.sharedMesh || !c.enabled || c.convex || c.isTrigger ||
            c.sharedMaterial || (int)c.cookingOptions != 30)
            throw new InvalidDataException($"MeshCollider mismatch for {model.name}.");
    }

    public static void VerifyEmbedded(string name)
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
        var folder = $"Assets/Embedded{name}/";
        var result = AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}{name}.prefab");
        void CompareNode(Transform a, Transform b)
        {
            if (a.name != b.name || a.childCount != b.childCount ||
                NumericChecks.Differs(Vector3.Distance(a.localPosition, b.localPosition), .0001f) ||
                NumericChecks.Differs(Quaternion.Angle(a.localRotation, b.localRotation), .01f) ||
                NumericChecks.Differs(Vector3.Distance(a.localScale, b.localScale), .0001f))
                throw new InvalidDataException($"Embedded transform mismatch at {name} {a.name} vs {b.name} child count {a.childCount} {b.childCount} position {a.localPosition} {b.localPosition} rotation {a.localRotation} {b.localRotation} scale {a.localScale} {b.localScale}");
            for (int i = 0; i < a.childCount; i++) CompareNode(a.GetChild(i), b.GetChild(i));
        }
        CompareNode(source.transform, result.transform);
        bool collider = name is "ColliderSample" or "ColliderMulti";
        VerifyCollider(source, collider);
        VerifyCollider(result, collider);
        if (name == "Disabled")
        {
            foreach (var model in new[] { source, result })
                if (!model.transform.Find("RigCamera") || !model.transform.Find("RigLight") ||
                    model.GetComponentInChildren<Camera>(true) || model.GetComponentInChildren<Light>(true))
                    throw new InvalidDataException("Expected camera and light transforms only.");
        }
        var filter = result.GetComponentInChildren<MeshFilter>();
        if (!filter.sharedMesh || !AssetDatabase.GetAssetPath(filter.sharedMesh).StartsWith(folder) ||
            filter.GetComponent<MeshRenderer>().sharedMaterials.Any(m => !m || !AssetDatabase.GetAssetPath(m).StartsWith(folder)))
            throw new InvalidDataException($"Unexpected resource path for {name}.");
        TriangleFixture.Compare(name, source, result, m => m.color);
    }

    public static void Verify()
    {
        var original = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Container.prefab");
        var flat = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Flat.prefab");
        if (!flat || PrefabUtility.GetPrefabAssetType(flat) != PrefabAssetType.Regular)
            throw new InvalidDataException("Expected a regular prefab.");
        long Id(Object obj)
        {
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long id))
                throw new InvalidDataException(obj.name);
            return id;
        }
        int count = 0;
        void Compare(Transform a, Transform b)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(b) || a.childCount != b.childCount ||
                (a.parent && a.name != b.name) || NumericChecks.Differs(Vector3.Distance(a.localPosition, b.localPosition), 0.0001f) ||
                NumericChecks.Differs(Quaternion.Angle(a.localRotation, b.localRotation), 0.01f) ||
                NumericChecks.Differs(Vector3.Distance(a.localScale, b.localScale), 0.0001f))
                throw new InvalidDataException($"Hierarchy or transform mismatch at {a.name} vs {b.name}");
            Object[] Objects(Transform t) => new Object[] { t.gameObject }.Concat(t.GetComponents<Component>()).ToArray();
            var left = Objects(a);
            var right = Objects(b);
            if (left.Length != right.Length) throw new InvalidDataException(a.name);
            for (int i = 0; i < left.Length; ++i)
            {
                if (left[i].GetType() != right[i].GetType() || Id(left[i]) != Id(right[i]))
                    throw new InvalidDataException($"{left[i]} {Id(left[i])} vs {right[i]} {Id(right[i])}");
                count++;
            }
            if (a.TryGetComponent<MeshFilter>(out var filter) &&
                (!filter.sharedMesh || filter.sharedMesh != b.GetComponent<MeshFilter>().sharedMesh ||
                !a.GetComponent<MeshRenderer>().sharedMaterials.SequenceEqual(b.GetComponent<MeshRenderer>().sharedMaterials)))
                throw new InvalidDataException($"Mesh or material mismatch at {a.name}");
            for (int i = 0; i < a.childCount; i++) Compare(a.GetChild(i), b.GetChild(i));
        }
        Compare(original.transform, flat.transform);
        foreach (var name in new[] { "ColliderSample", "ColliderMulti", "Sample", "Binary", "Colored", "Multi", "SwapSample", "SwapColored", "SwapMulti", "Disabled" }) VerifyEmbedded(name);
        NumericChecks.Report("static");
        var bases = Directory.GetFiles("Assets", "Basis_*.fbx");
        if (bases.Length != 49) throw new InvalidDataException("Expected all axis permutations and one multi-root model.");
        foreach (string file in bases) VerifyEmbedded(Path.GetFileNameWithoutExtension(file));
        NumericChecks.Report("axes");
        var baked = Directory.GetFiles("Assets", "Baked_*.fbx");
        if (baked.Length != 50) throw new InvalidDataException("Expected 50 baked models.");
        foreach (string file in baked) VerifyEmbedded(Path.GetFileNameWithoutExtension(file));
        NumericChecks.Report("baked");
        Debug.Log($"probe verified {count} objects");
    }
}
