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
        var original = source.GetComponentInChildren<MeshFilter>();
        var copy = result.GetComponentInChildren<MeshFilter>();
        var mesh = copy.sharedMesh;
        var reference = original.sharedMesh;
        var colors = original.GetComponent<MeshRenderer>().sharedMaterials;
        var materials = copy.GetComponent<MeshRenderer>().sharedMaterials;
        bool multi = name is "Multi" or "SwapMulti" or "ColliderMulti";
        bool colored = name is "Colored" or "Layers" or "SwapColored" or "Baked_Colored";
        int slots = multi ? 2 : 1;
        if (!mesh || !AssetDatabase.GetAssetPath(mesh).StartsWith(folder) ||
            materials.Any(m => !m || !AssetDatabase.GetAssetPath(m).StartsWith(folder)) ||
            mesh.subMeshCount != slots || reference.subMeshCount != slots ||
            materials.Length != slots || colors.Length != slots)
            throw new InvalidDataException($"Unexpected resources or slot count for {name}.");

        int count = slots * 3;
        int uvCount = multi ? 8 : colored ? 1 : 0;
        if (mesh.vertexCount != count || mesh.normals.Length != count || mesh.tangents.Length != count ||
            mesh.colors.Length != reference.colors.Length || mesh.colors.Length != (colored ? count : 0))
            throw new InvalidDataException($"{name} vertex channel count mismatch.");

        for (int slot = 0; slot < slots; slot++)
        {
            if (NumericChecks.Differs(Vector4.Distance(colors[slot].color, materials[slot].color), .0001f))
                throw new InvalidDataException($"{name} slot {slot}: {colors[slot].color} vs {materials[slot].color}");
            int[] a = reference.GetTriangles(slot), b = mesh.GetTriangles(slot);
            if (a.Length != 3 || b.Length != 3) throw new InvalidDataException("Expected one triangle per slot.");
            // A cyclic shift of the first corner is harmless. Reversing winding is not.
            int shift = System.Array.FindIndex(b, index =>
                Vector3.Distance(reference.vertices[a[0]], mesh.vertices[index]) < .0001f);
            if (shift < 0) throw new InvalidDataException($"{name} slot {slot} missing first corner.");
            for (int i = 0; i < 3; i++)
            {
                int src = a[i], dst = b[(shift + i) % 3];
                if (NumericChecks.Differs(Vector3.Distance(reference.vertices[src], mesh.vertices[dst]), .0001f) ||
                    NumericChecks.Differs(Vector3.Distance(reference.normals[src], mesh.normals[dst]), .0001f) ||
                    NumericChecks.Differs(Vector4.Distance(reference.tangents[src], mesh.tangents[dst]), .0001f) ||
                    (mesh.colors.Length != 0 && NumericChecks.Differs(Vector4.Distance(reference.colors[src], mesh.colors[dst]), .0001f)))
                    throw new InvalidDataException($"{name} slot {slot} corner {i} geometry, winding or attributes differ.");
                for (int channel = 0; channel < 8; channel++)
                {
                    var left = new List<Vector2>();
                    var right = new List<Vector2>();
                    reference.GetUVs(channel, left);
                    mesh.GetUVs(channel, right);
                    if (left.Count != right.Count || left.Count != (channel < uvCount ? count : 0) ||
                        (left.Count > 0 && NumericChecks.Differs(Vector2.Distance(left[src], right[dst]), .0001f)))
                        throw new InvalidDataException($"{name} slot {slot} corner {i} UV{channel} mismatch.");
                }
            }
        }
        Debug.Log($"FBX_COMPARE {name} vertices={count} submeshes={slots} uvSets={uvCount} colors={mesh.colors.Length}");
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

internal static class NumericChecks
{
    static readonly Dictionary<double, (int Count, int Nonzero, double Max)> errors = new();

    public static bool Differs(double error, double limit)
    {
        if (!(error >= 0 && error <= limit)) return true;
        errors.TryGetValue(limit, out var stats);
        errors[limit] = (stats.Count + 1, stats.Nonzero + (error == 0 ? 0 : 1), System.Math.Max(error, stats.Max));
        return false;
    }

    public static void Report(string group)
    {
        foreach (var pair in errors)
        {
            var s = pair.Value;
            Debug.Log($"FBX_NUMERIC {group} limit={pair.Key:G7} max={s.Max:G7} exact={s.Count-s.Nonzero} withinTolerance={s.Nonzero}");
        }
        errors.Clear();
    }
}
