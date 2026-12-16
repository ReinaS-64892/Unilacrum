using System.Linq;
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
        var part = Instance("Sample.fbx");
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
        Instance("Final.prefab").transform.SetParent(container.transform, false);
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
}
