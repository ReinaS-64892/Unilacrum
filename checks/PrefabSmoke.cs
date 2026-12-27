// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class PrefabSmoke
{
    static GameObject Load(string name) =>
        AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + name + ".prefab");

    static GameObject Instance(string name) => (GameObject)PrefabUtility.InstantiatePrefab(Load(name));

    static void Save(GameObject root, string name)
    {
        PrefabUtility.SaveAsPrefabAsset(root, "Assets/" + name + ".prefab");
        Object.DestroyImmediate(root);
    }

    public static void Create()
    {
        EditorSettings.serializationMode = SerializationMode.ForceText;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var original = new GameObject("Base");
        original.AddComponent<MeshFilter>();
        new GameObject("Keep").transform.SetParent(original.transform);
        new GameObject("Remove").transform.SetParent(original.transform);
        Save(original, "Base");

        var variant = Instance("Base");
        Object.DestroyImmediate(variant.GetComponent<MeshFilter>());
        Object.DestroyImmediate(variant.transform.GetChild(1).gameObject);
        new GameObject("Added").transform.SetParent(variant.transform);
        variant.AddComponent<UnilacrumProbe>().label = "added";
        var keep = variant.transform.GetChild(0);
        keep.localPosition = new Vector3(3, 4, 5);
        PrefabUtility.RecordPrefabInstancePropertyModifications(keep);
        Save(variant, "Variant");

        var parent = new GameObject("Nested");
        new GameObject("First").transform.SetParent(parent.transform);
        var nested = Instance("Variant");
        nested.transform.SetParent(parent.transform);
        new GameObject("Last").transform.SetParent(parent.transform);
        var probe = nested.GetComponent<UnilacrumProbe>();
        probe.anchor = parent.transform;
        probe.label = "nested";
        PrefabUtility.RecordPrefabInstancePropertyModifications(probe);
        parent.AddComponent<UnilacrumProbe>().other = probe;
        Save(parent, "Nested");

        var top = Instance("Nested");
        top.transform.position = new Vector3(7, 8, 9);
        PrefabUtility.RecordPrefabInstancePropertyModifications(top.transform);
        var extra = Instance("Base");
        extra.transform.SetParent(top.transform.GetChild(0));
        EditorSceneManager.SaveScene(scene, "Assets/Layout.unity");
    }

    public static void Check()
    {
        if (PrefabUtility.GetPrefabAssetType(Load("Variant")) != PrefabAssetType.Variant ||
            PrefabUtility.GetCorrespondingObjectFromSource(Load("Variant")) != Load("Base"))
            throw new InvalidDataException("Variant lost its source.");
        var scene = EditorSceneManager.OpenScene("Assets/Layout.unity");
        var top = scene.GetRootGameObjects()[0];
        var nested = top.transform.GetChild(1);
        var probe = nested.GetComponent<UnilacrumProbe>();
        if (top.transform.position != new Vector3(7, 8, 9) || top.transform.childCount != 3 ||
            top.transform.GetChild(0).GetChild(0).name != "Base" || top.transform.GetChild(2).name != "Last" ||
            nested.childCount != 2 || nested.GetChild(0).localPosition != new Vector3(3, 4, 5) ||
            nested.GetChild(1).name != "Added" || nested.GetComponent<MeshFilter>() ||
            !probe || probe.label != "nested" || probe.anchor != top.transform ||
            top.GetComponent<UnilacrumProbe>().other != probe || !PrefabUtility.IsPartOfPrefabInstance(top))
            throw new InvalidDataException("Prefab overrides or references changed.");
        if (PrefabUtility.GetCorrespondingObjectFromSource(top) != Load("Nested"))
            throw new InvalidDataException("Scene lost the nested prefab source.");
        PrefabUtility.UnpackPrefabInstance(top, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        if (PrefabUtility.IsPartOfPrefabInstance(nested.gameObject) || probe.anchor != top.transform ||
            top.GetComponent<UnilacrumProbe>().other != probe || nested.GetChild(1).name != "Added")
            throw new InvalidDataException("Unpacking changed the restored hierarchy.");
        Debug.Log("UNILACRUM_PREFAB_OK " + Application.unityVersion);
    }
}
