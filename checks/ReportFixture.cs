// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Only run in a fresh temporary fixture project.
public static class ReportFixture
{
    public static void Create()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var root = new GameObject("Root");
        var child = new GameObject("Child");
        child.transform.SetParent(root.transform);
        child.transform.localPosition = new Vector3(1, 2, 3);
        child.transform.localRotation = Quaternion.Euler(35, 60, 15);
        root.SetActive(false);
        child.tag = "Player";
        child.layer = 5;
        GameObjectUtility.SetStaticEditorFlags(child, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic);
        EditorSceneManager.SaveScene(scene, "Assets/Hierarchy.unity");
        root.AddComponent<MeshFilter>();
        PrefabUtility.SaveAsPrefabAsset(root, "Assets/Partial.prefab");
        var material = new Material(Shader.Find("Unlit/Color"));
        AssetDatabase.CreateAsset(material, "Assets/Color.mat");
        root.AddComponent<MeshRenderer>().sharedMaterial = material;
        var linked = PrefabUtility.SaveAsPrefabAsset(root, "Assets/Linked.prefab");
        AssetDatabase.SaveAssets();
        var renderer = linked.GetComponent<MeshRenderer>();
        if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(renderer, out string source, out long sourceId) ||
            !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(renderer.sharedMaterial, out string target, out long targetId))
            throw new System.InvalidOperationException("Expected persistent renderer and material IDs.");
        System.IO.File.WriteAllLines(System.IO.Path.Combine(Application.dataPath, "..", "ids.txt"),
            new[] { source, sourceId.ToString(), target, targetId.ToString() });
    }
}
